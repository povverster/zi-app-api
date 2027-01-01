using System.Text.RegularExpressions;

using ZiApp.Domain.Instruments;

namespace ZiApp.Application.BrokerImports;

public sealed record BrokerAsset(string Symbol, string? Name);

/// <summary>The assets named in one Freedom24 export. Amounts, account details and operations are not kept.</summary>
public sealed partial record Freedom24Export(IReadOnlyList<BrokerAsset> Assets, IReadOnlyList<string> UnsupportedTickers)
{
    private const string UsSuffix = ".US";
    private const int MaximumCommentLength = 2000;

    internal static readonly string[] TradeColumns = ["Number", "Date", "Settlement", "Ticker", "Direction",
        "Quantity", "Price", "Amount", "Currency", "Profit", "Fee", "Commission currency"];
    internal static readonly string[] CashColumns = ["Operation №", "Date", "Direction", "Comment", "Amount", "Currency"];

    /// <summary>Returns null when the file is not a Freedom24 "Trades" or "cash flow" workbook in English.</summary>
    public static Freedom24Export? TryRead(Stream workbook)
    {
        try
        {
            foreach (var rows in XlsxReader.Read(workbook))
            {
                if (rows.Count == 0) { continue; }
                if (Columns(rows[0], TradeColumns) is { } trades)
                {
                    return Collect(rows.Skip(1).Select(row => (row.GetValueOrDefault(trades["Ticker"]), (string?)null)));
                }

                if (Columns(rows[0], CashColumns) is { } cash)
                {
                    return Collect(rows.Skip(1).Select(row => FromComment(row.GetValueOrDefault(cash["Comment"]))));
                }
            }

            return null;
        }
        catch (InvalidDataException)
        {
            return null;
        }
    }

    // Columns are found by title, so a reordered or extended export still works.
    internal static Dictionary<string, string>? Columns(IReadOnlyDictionary<string, string> header, string[] required)
    {
        var columns = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var (letter, title) in header) { columns.TryAdd(title.Trim(), letter); }
        return required.All(columns.ContainsKey) ? columns : null;
    }

    private static Freedom24Export Collect(IEnumerable<(string? Ticker, string? Name)> found)
    {
        var names = new SortedDictionary<string, string?>(StringComparer.Ordinal);
        var unsupported = new SortedSet<string>(StringComparer.Ordinal);
        foreach (var (raw, name) in found)
        {
            string ticker = raw?.Trim().ToUpperInvariant() ?? "";
            // A currency exchange such as EUR/USD is not an asset.
            if (ticker.Length == 0 || ticker.Contains('/', StringComparison.Ordinal)) { continue; }
            if (Symbol(ticker) is not { } symbol)
            {
                unsupported.Add(Shorten(ticker));
                continue;
            }

            // Exports list the newest operation first. Keep the most recent name.
            if (names.GetValueOrDefault(symbol) is null) { names[symbol] = name; }
        }

        return new(names.Select(item => new BrokerAsset(item.Key, item.Value)).ToList(), unsupported.ToList());
    }

    /// <summary>Returns DEMO for DEMO.US, or null for a ticker from another market.</summary>
    internal static string? Symbol(string ticker) => ticker.EndsWith(UsSuffix, StringComparison.Ordinal)
        ? Instrument.NormalizeSymbol(ticker[..^UsSuffix.Length]) : null;

    internal static string Shorten(string ticker) => ticker.Length > 40 ? ticker[..40] : ticker;

    // Dividends carry the asset name: "... (Example Fund ETF (DEMO.US)), record date ...".
    // Taxes and trading fees carry only the ticker: "( DEMO.US )" or "(Trade 123 buy DEMO.US )".
    // The words around them change with the account language, so only the brackets are matched.
    internal static (string? Ticker, string? Name) FromComment(string? comment)
    {
        if (comment is null || comment.Length > MaximumCommentLength) { return default; }
        if (NamedPattern().Match(comment) is { Success: true } named)
        {
            string name = named.Groups["name"].Value.Trim();
            return (named.Groups["ticker"].Value, name.Length is > 0 and <= 300 ? name : null);
        }

        return TickerPattern().Match(comment) is { Success: true } plain ? (plain.Groups["ticker"].Value, null) : default;
    }

    [GeneratedRegex(@"\((?<name>.+?)\(\s*(?<ticker>[A-Z0-9][A-Z0-9.\-]*\.[A-Z]{2,4})\s*\)\s*\)", RegexOptions.CultureInvariant, 1000)]
    private static partial Regex NamedPattern();

    [GeneratedRegex(@"\(\s*(?:\w+\s+[0-9]+\s+\w+\s+)?(?<ticker>[A-Z0-9][A-Z0-9.\-]*\.[A-Z]{2,4})\s*\)", RegexOptions.CultureInvariant, 1000)]
    private static partial Regex TickerPattern();
}
