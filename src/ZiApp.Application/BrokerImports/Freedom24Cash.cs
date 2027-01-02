using System.Globalization;
using System.Text.RegularExpressions;

using ZiApp.Domain.Portfolios;

namespace ZiApp.Application.BrokerImports;

/// <param name="AmountUsd">What the account received, or what a fee cost.</param>
/// <param name="DeductedUsd">The deposit fee or withheld tax that the amount no longer contains.</param>
/// <param name="Numbers">The broker's operation numbers, separated by spaces. The first one identifies the movement.</param>
public sealed record BrokerCashMovement(CashMovementKind Kind, string? Symbol, DateTimeOffset AtUtc,
    decimal AmountUsd, decimal DeductedUsd, string Numbers);

/// <summary>Deposits, dividends and broker fees of one Freedom24 "cash flow" export. Comments are never kept.</summary>
/// <param name="LastOperationAtUtc">The export is complete at least up to here.</param>
/// <param name="UnconvertedEur">Euros that were deposited but not sold for dollars yet.</param>
/// <param name="UnsupportedOperations">Kinds of operations this import does not know. Then nothing may be imported.</param>
/// <param name="InvalidRow">The first worksheet row that cannot be read exactly. Then nothing may be imported.</param>
/// <param name="UnfundedConversion">The number of a currency exchange that sells more euros than were deposited.</param>
public sealed partial record Freedom24Cash(IReadOnlyList<BrokerCashMovement> Movements, DateTimeOffset? LastOperationAtUtc,
    decimal UnconvertedEur, IReadOnlyList<string> UnsupportedTickers, IReadOnlyList<string> UnsupportedOperations,
    int? InvalidRow = null, string? UnfundedConversion = null)
{
    // A dividend has a few operations. The limit keeps any file within the database column.
    private const int MaximumNumbers = 40;

    /// <summary>When the broker created the file, if it says so. It has everything until then, also when nothing happened.</summary>
    public DateTimeOffset? ExportedAtUtc { get; init; }

    /// <summary>Returns null when the file is not a Freedom24 "cash flow" workbook in English.</summary>
    /// <param name="trades">The "Trades" export of the same account. It has the dollars received for euros.</param>
    public static Freedom24Cash? TryRead(Stream workbook, Freedom24Trades trades)
    {
        ArgumentNullException.ThrowIfNull(trades);
        try
        {
            foreach (var rows in XlsxReader.Read(workbook, out var created))
            {
                if (rows.Count > 0 && Freedom24Export.Columns(rows[0], Freedom24Export.CashColumns) is { } columns)
                {
                    return Collect(rows, columns, trades) with { ExportedAtUtc = created };
                }
            }

            return null;
        }
        catch (InvalidDataException)
        {
            return null;
        }
    }

    private static Freedom24Cash Collect(IReadOnlyList<IReadOnlyDictionary<string, string>> rows,
        Dictionary<string, string> columns, Freedom24Trades trades)
    {
        string Cell(int row, string title) => rows[row].GetValueOrDefault(columns[title])?.Trim() ?? "";
        var operations = new List<Operation>();
        var numbers = new HashSet<string>(StringComparer.Ordinal);
        for (int row = 1; row < rows.Count; row++)
        {
            if (rows[row].Values.All(string.IsNullOrWhiteSpace)) { continue; }
            string number = Cell(row, "Operation №"), direction = Cell(row, "Direction"), currency = Cell(row, "Currency");
            if (number.Length is 0 or > 20 || number.Contains(' ', StringComparison.Ordinal) || !numbers.Add(number)
                || direction.Length == 0 || currency.Length == 0 || Freedom24Trades.Time(Cell(row, "Date")) is not { } time
                || Signed(Cell(row, "Amount")) is not { } amount)
            {
                return Invalid(row + 1);
            }

            operations.Add(new(row + 1, number, direction, Cell(row, "Comment"), time, amount, currency));
        }

        var utc = Clock(operations, trades);
        foreach (var operation in operations) { operation.AtUtc = utc(operation.Time); }
        operations = operations.OrderBy(item => item.AtUtc).ThenBy(item => item.Number.Length)
            .ThenBy(item => item.Number, StringComparer.Ordinal).ToList();

        var movements = new List<BrokerCashMovement>();
        var deposits = new List<Deposit>();
        var payouts = new List<(Operation Operation, string Symbol, string Record)>();
        var unsupported = new SortedSet<string>(StringComparer.Ordinal);
        var tickers = new SortedSet<string>(StringComparer.Ordinal);
        // A deposit fee needs its deposit, so the fees come last.
        foreach (var operation in operations.Where(item => item.Amount != 0m).OrderBy(item => item.Direction == "Other fees"))
        {
            switch (operation.Direction)
            {
                // The "Trades" export already contains these.
                case "Trading fee" when operation.Amount < 0m: break;
                case "Card payment" or "Bank transfer" or "Account funding via digital assets" or "Pay commission fees with points"
                    when operation.Amount > 0m && operation.Currency is "USD" or "EUR":
                    deposits.Add(new(operation));
                    break;
                case "Other fees" when operation.Amount < 0m && FeeTarget(operation, deposits) is { } deposit:
                    if (-operation.Amount >= deposit.Operation.Amount) { return Invalid(operation.Row); }
                    deposit.Fee = operation;
                    break;
                case "Other fees" or "Negative cash balance fee" when operation is { Amount: < 0m, Currency: "USD" }:
                    movements.Add(new(CashMovementKind.Fee, null, operation.AtUtc, -operation.Amount, 0m, operation.Number));
                    break;
                case "Dividends" or "Taxes" when operation.Currency == "USD"
                    && Freedom24Export.FromComment(operation.Comment).Ticker is { } ticker
                    && RecordDatePattern().Match(operation.Comment) is { Success: true } record:
                    if (Freedom24Export.Symbol(ticker) is { } symbol) { payouts.Add((operation, symbol, record.Value)); }
                    else { tickers.Add(Freedom24Export.Shorten(ticker)); }
                    break;
                default:
                    unsupported.Add($"{Freedom24Export.Shorten(operation.Direction)} "
                        + $"({(operation.Amount > 0m ? "+" : "−")}{Freedom24Export.Shorten(operation.Currency)})");
                    break;
            }
        }

        if (unsupported.Count == 0
            && Convert(deposits.Where(item => item.Operation.Currency == "EUR"), trades.Conversions, movements) is { } unfunded)
        {
            return new([], null, 0m, [], [], UnfundedConversion: unfunded);
        }

        movements.AddRange(deposits.Where(item => item.Operation.Currency == "USD").Select(item => new BrokerCashMovement(
            CashMovementKind.Deposit, null, item.Operation.AtUtc, item.Left, -(item.Fee?.Amount ?? 0m), Join(item.Numbers))));
        // A tax belongs to its dividend. The broker can also cancel both and pay again, sometimes in another year.
        // Everything of one day is one movement, so the cash is right at every market close.
        movements.AddRange(payouts.GroupBy(item => (item.Symbol, item.Record, item.Operation.AtUtc.Date)).Select(group =>
            new BrokerCashMovement(CashMovementKind.NetDividend, group.Key.Symbol, group.Max(item => item.Operation.AtUtc),
                group.Sum(item => item.Operation.Amount),
                -group.Where(item => item.Operation.Direction == "Taxes").Sum(item => item.Operation.Amount),
                Join(group.Select(item => item.Operation.Number)))).Where(item => item.AmountUsd != 0m));
        return new(movements.OrderBy(item => item.AtUtc).ThenBy(item => item.Numbers, StringComparer.Ordinal).ToList(),
            operations is [.., var last] ? last.AtUtc : null,
            deposits.Where(item => item.Operation.Currency == "EUR").Sum(item => item.Left), tickers.ToList(), unsupported.ToList());
    }

    // Euros are sold in the order they arrived. Returns the number of a sale without enough euros.
    private static string? Convert(IEnumerable<Deposit> euros, IEnumerable<BrokerConversion> conversions, List<BrokerCashMovement> movements)
    {
        var waiting = new Queue<Deposit>(euros);
        foreach (var sale in conversions.OrderBy(item => item.ExecutedAtUtc).ThenBy(item => item.Number, StringComparer.Ordinal))
        {
            decimal open = sale.Eur, fee = 0m;
            var numbers = new List<string> { sale.Number };
            while (open > 0m)
            {
                if (!waiting.TryPeek(out var next) || next.Operation.AtUtc.Date > sale.ExecutedAtUtc.Date) { return sale.Number; }
                decimal part = Math.Min(open, next.Left);
                fee -= (next.Fee?.Amount ?? 0m) * part / (next.Operation.Amount + (next.Fee?.Amount ?? 0m));
                numbers.AddRange(next.Numbers);
                open -= part;
                next.Sold += part;
                if (next.Left == 0m) { waiting.Dequeue(); }
            }

            movements.Add(new(CashMovementKind.Deposit, null, sale.ExecutedAtUtc, sale.Usd,
                Math.Round(fee * sale.Usd / sale.Eur, 2, MidpointRounding.AwayFromZero), Join(numbers)));
        }

        return null;
    }

    // The comment of a deposit fee names the amount it was calculated from. The fee itself is smaller.
    private static Deposit? FeeTarget(Operation fee, List<Deposit> deposits)
    {
        decimal amount = NumberPattern().Matches(fee.Comment)
            .Select(match => decimal.Parse(match.Value, NumberStyles.AllowDecimalPoint, CultureInfo.InvariantCulture))
            .DefaultIfEmpty().Max();
        return deposits.LastOrDefault(item => item.Fee is null && item.Operation.Currency == fee.Currency
            && item.Operation.Amount == amount && item.Operation.AtUtc <= fee.AtUtc
            && fee.AtUtc - item.Operation.AtUtc <= TimeSpan.FromDays(1));
    }

    // The file names no time zone. Each trading fee has the time of its trade, whose UTC time is known.
    // Without one, the times are UTC in the European summer and one hour ahead of it in the winter.
    private static Func<DateTime, DateTimeOffset> Clock(List<Operation> operations, Freedom24Trades trades)
    {
        var executed = trades.Trades.ToDictionary(trade => trade.Number, trade => trade.ExecutedAtUtc.DateTime, StringComparer.Ordinal);
        var hours = operations.Where(item => item.Direction == "Trading fee")
            .Select(item => (item.Time, Trade: TradePattern().Match(item.Comment).Groups["number"].Value))
            .Where(item => executed.ContainsKey(item.Trade))
            .Select(item => (Summer: Freedom24Trades.IsEuropeanSummer(item.Time), Ahead: item.Time - executed[item.Trade]))
            .Where(item => item.Ahead.Ticks % TimeSpan.TicksPerHour == 0 && item.Ahead.Duration() <= TimeSpan.FromHours(3))
            .GroupBy(item => item.Summer).ToDictionary(group => group.Key,
                group => group.GroupBy(item => item.Ahead).MaxBy(same => same.Count())!.Key);
        return time => new(time - hours.GetValueOrDefault(Freedom24Trades.IsEuropeanSummer(time),
            TimeSpan.FromHours(Freedom24Trades.IsEuropeanSummer(time) ? 0 : 1)), TimeSpan.Zero);
    }

    private static string Join(IEnumerable<string> numbers) => string.Join(' ', numbers.Distinct(StringComparer.Ordinal).Take(MaximumNumbers));

    private static decimal? Signed(string text) => text.StartsWith('-') ? -Freedom24Trades.Amount(text[1..]) : Freedom24Trades.Amount(text);

    private static Freedom24Cash Invalid(int row) => new([], null, 0m, [], [], row);

    [GeneratedRegex(@"[0-9]{4}-[0-9]{2}-[0-9]{2}", RegexOptions.CultureInvariant, 1000)]
    private static partial Regex RecordDatePattern();

    [GeneratedRegex(@"(?<![0-9.\-])[0-9]{1,15}(\.[0-9]{1,8})?(?![0-9%\-]|\.[0-9])", RegexOptions.CultureInvariant, 1000)]
    private static partial Regex NumberPattern();

    [GeneratedRegex(@"\(\s*\w+\s+(?<number>[0-9]+)\s", RegexOptions.CultureInvariant, 1000)]
    private static partial Regex TradePattern();

    private sealed record Operation(int Row, string Number, string Direction, string Comment, DateTime Time, decimal Amount, string Currency)
    {
        public DateTimeOffset AtUtc { get; set; }
    }

    private sealed class Deposit(Operation operation)
    {
        public Operation Operation { get; } = operation;
        public Operation? Fee { get; set; }
        public decimal Sold { get; set; }
        public decimal Left => Operation.Amount + (Fee?.Amount ?? 0m) - Sold;
        public IEnumerable<string> Numbers => Fee is null ? [Operation.Number] : [Operation.Number, Fee.Number];
    }
}