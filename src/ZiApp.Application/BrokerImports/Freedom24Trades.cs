using System.Globalization;

using ZiApp.Domain.Transactions;

namespace ZiApp.Application.BrokerImports;

/// <param name="Number">The broker's own number, unique for every trade.</param>
public sealed record BrokerTrade(string Number, string Symbol, TradeSide Side, DateTimeOffset ExecutedAtUtc,
    decimal Quantity, decimal UnitPriceUsd, decimal FeeUsd);

/// <summary>The stock and ETF trades of one Freedom24 "Trades" export.</summary>
/// <param name="CurrencyExchanges">Rows such as EUR/USD. They are not trades in an asset.</param>
/// <param name="InvalidRow">The first worksheet row that cannot be read exactly. Then nothing may be imported.</param>
public sealed record Freedom24Trades(IReadOnlyList<BrokerTrade> Trades, IReadOnlyList<string> UnsupportedTickers,
    int CurrencyExchanges, int? InvalidRow = null)
{
    private const int SecondsPerDay = 86_400;

    /// <summary>Returns null when the file is not a Freedom24 "Trades" workbook in English.</summary>
    public static Freedom24Trades? TryRead(Stream workbook)
    {
        try
        {
            foreach (var rows in XlsxReader.Read(workbook))
            {
                if (rows.Count > 0 && Freedom24Export.Columns(rows[0], Freedom24Export.TradeColumns) is { } columns)
                {
                    return Collect(rows, columns);
                }
            }

            return null;
        }
        catch (InvalidDataException)
        {
            return null;
        }
    }

    private static Freedom24Trades Collect(IReadOnlyList<IReadOnlyDictionary<string, string>> rows, Dictionary<string, string> columns)
    {
        string Cell(int row, string title) => rows[row].GetValueOrDefault(columns[title])?.Trim() ?? "";
        var hours = MissingHours(Enumerable.Range(1, rows.Count - 1).Select(row => Time(Cell(row, "Settlement"))));
        var trades = new List<BrokerTrade>();
        var numbers = new HashSet<string>(StringComparer.Ordinal);
        var unsupported = new SortedSet<string>(StringComparer.Ordinal);
        int exchanges = 0;
        for (int row = 1; row < rows.Count; row++)
        {
            if (rows[row].Values.All(string.IsNullOrWhiteSpace)) { continue; }
            string ticker = Cell(row, "Ticker").ToUpperInvariant();
            if (ticker.Contains('/', StringComparison.Ordinal)) { exchanges++; continue; }
            if (ticker.Length > 0 && Freedom24Export.Symbol(ticker) is null)
            {
                unsupported.Add(Freedom24Export.Shorten(ticker));
                continue;
            }

            string number = Cell(row, "Number");
            TradeSide? side = Cell(row, "Direction").ToUpperInvariant() switch
            {
                "BUY" => TradeSide.Buy,
                "SELL" => TradeSide.Sell,
                _ => null,
            };
            string fee = Cell(row, "Fee");
            if (number.Length is 0 or > 200 || !numbers.Add(number) || side is null || Freedom24Export.Symbol(ticker) is not { } symbol
                || Time(Cell(row, "Date")) is not { } time
                || Amount(Cell(row, "Quantity")) is not { } quantity || quantity == 0m
                || Amount(Cell(row, "Price")) is not { } price || price == 0m
                || Amount(fee.Length == 0 ? "0" : fee) is not { } commission
                || Amount(Cell(row, "Amount")) is not { } total
                || Cell(row, "Currency") != "USD" || commission > 0m && Cell(row, "Commission currency") != "USD"
                // Another unit, such as a bond price in percent, must not be saved as a price per share.
                || Math.Abs(quantity * price - total) > 0.01m)
            {
                return new([], [], 0, row + 1);
            }

            trades.Add(new(number, symbol, side.Value,
                new DateTimeOffset(time.AddHours(hours(IsEuropeanSummer(time))), TimeSpan.Zero), quantity, price, commission));
        }

        // Trades of the same second keep the order of the broker's numbers.
        return new(trades.OrderBy(trade => trade.ExecutedAtUtc).ThenBy(trade => trade.Number.Length)
            .ThenBy(trade => trade.Number, StringComparer.Ordinal).ToList(), unsupported.ToList(), exchanges);
    }

    // The file names no time zone. Its times are UTC in the European summer and one hour behind UTC in the
    // winter. The settlement date is a midnight moved by the same hours, so the file itself shows the difference.
    private static Func<bool, int> MissingHours(IEnumerable<DateTime?> settlements)
    {
        var found = settlements.OfType<DateTime>().GroupBy(IsEuropeanSummer).ToDictionary(group => group.Key,
            group => group.GroupBy(time => time.AddHours(12).Date - time).MaxBy(same => same.Count())!.Key);
        return summer => found.TryGetValue(summer, out var gap) && gap.Ticks % TimeSpan.TicksPerHour == 0
            && Math.Abs(gap.Hours) <= 3 ? gap.Hours : summer ? 0 : 1;
    }

    // Clocks change on the last Sunday of March and October, when no US exchange is open.
    private static bool IsEuropeanSummer(DateTime time) =>
        time >= LastSunday(time.Year, 3) && time < LastSunday(time.Year, 10);

    private static DateTime LastSunday(int year, int month)
    {
        var last = new DateTime(year, month, 31);
        return last.AddDays(-(int)last.DayOfWeek);
    }

    // Excel counts days from 1899-12-30 and keeps the time as a fraction of a day.
    private static DateTime? Time(string serial) => Amount(serial) is { } days and >= 36_526m and < 109_575m
        ? new DateTime(1899, 12, 30).AddSeconds((double)Math.Round(days * SecondsPerDay)) : null;

    // Excel can store 0.3 as 0.30000000000000004. Eight places are more than the broker uses.
    private static decimal? Amount(string text) =>
        decimal.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out decimal value)
            && value is >= 0m and < 1_000_000_000_000m ? Math.Round(value, 8) : null;
}
