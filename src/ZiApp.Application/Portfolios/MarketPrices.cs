using ZiApp.Domain.MarketData;

namespace ZiApp.Application.Portfolios;

/// <summary>Finds the closing price that was known at the end of a day.</summary>
internal sealed class MarketPrices
{
    // An asset can have days without a trade, and the source misses some days. A longer hole means that prices are missing.
    private const int MaximumAge = 10;
    private static readonly TimeZoneInfo NewYork = TimeZoneInfo.FindSystemTimeZoneById("America/New_York");
    private readonly Dictionary<string, (int[] Days, MarketClose[] Closes)> _symbols;

    public MarketPrices(IEnumerable<MarketClose> closes)
    {
        var all = closes.ToList();
        _symbols = all.GroupBy(item => item.Symbol, StringComparer.Ordinal).ToDictionary(group => group.Key, group =>
        {
            var sorted = group.OrderBy(item => item.Day).ToArray();
            return (sorted.Select(item => item.Day.DayNumber).ToArray(), sorted);
        }, StringComparer.Ordinal);
        Days = all.Select(item => item.Day).Distinct().Order().ToList();
    }

    /// <summary>Every day on which something was traded, oldest first.</summary>
    public IReadOnlyList<DateOnly> Days { get; }

    public bool Has(string symbol) => _symbols.ContainsKey(symbol);

    public DateOnly? Newest(string symbol) => _symbols.TryGetValue(symbol, out var known) ? known.Closes[^1].Day : null;

    /// <summary>After the newest price this is always the newest one. <see cref="IsOld"/> tells when people must know that.</summary>
    public MarketClose? At(string symbol, DateOnly day)
    {
        if (!_symbols.TryGetValue(symbol, out var known)) { return null; }
        int place = Array.BinarySearch(known.Days, day.DayNumber);
        if (place < 0) { place = ~place - 1; }
        return place >= 0 && (place == known.Days.Length - 1 || !IsOld(known.Closes[place], day)) ? known.Closes[place] : null;
    }

    public static bool IsOld(MarketClose close, DateOnly day) => day.DayNumber - close.Day.DayNumber > MaximumAge;

    /// <summary>The end of trading in New York. On a few short days nothing happens in the hours before it.</summary>
    public static DateTimeOffset CloseOf(DateOnly day) =>
        TimeZoneInfo.ConvertTimeToUtc(day.ToDateTime(new TimeOnly(16, 0)), NewYork);

    public static DateOnly DayOf(DateTimeOffset instant) => DateOnly.FromDateTime(TimeZoneInfo.ConvertTime(instant, NewYork).DateTime);
}
