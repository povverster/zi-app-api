using System.Globalization;
using System.Net.Http.Json;
using System.Text.Json;

using ZiApp.Application.MarketData;
using ZiApp.Domain.MarketData;

namespace ZiApp.Infrastructure.MarketData;

/// <summary>
/// Daily prices from Freedom24's public service, without an account or a key.
/// The request, the answer, the limits and the known faults are in docs/market-prices/freedom24-prices.md.
/// </summary>
public sealed class Freedom24PriceClient(HttpClient httpClient) : IMarketPriceClient
{
    public static readonly Uri Source = new("https://tradernet.com/api/getHloc");
    private const int MaximumBytes = 4 * 1024 * 1024;
    private static readonly TimeSpan Limit = TimeSpan.FromSeconds(20);

    public async Task<MarketPriceResult> FetchAsync(string symbol, DateOnly from, CancellationToken cancellationToken)
    {
        // With ClosedRay the source ignores the last date and answers up to today.
        string day = string.Create(CultureInfo.InvariantCulture, $"{from:yyyy-MM-dd} 00:00");
        using var content = JsonContent.Create(new
        {
            id = symbol, timeframe = 1440, date_from = day, date_to = day, count = -1, intervalMode = "ClosedRay",
        });
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeout.CancelAfter(Limit);
        int? status = null;
        try
        {
            using var response = await httpClient.PostAsync(Source, content, timeout.Token);
            status = (int)response.StatusCode;
            if (!response.IsSuccessStatusCode) { return new(null, MarketPriceError.Unavailable, status); }
            if (response.Content.Headers.ContentLength > MaximumBytes) { return new(null, MarketPriceError.InvalidResponse, status); }
            await response.Content.LoadIntoBufferAsync(MaximumBytes, timeout.Token);
            using var document = await JsonDocument.ParseAsync(await response.Content.ReadAsStreamAsync(timeout.Token),
                new JsonDocumentOptions { MaxDepth = 16 }, timeout.Token);
            return Read(symbol, document.RootElement) with { HttpStatus = status };
        }
        catch (Exception error) when (error is HttpRequestException or IOException
            || (error is OperationCanceledException && !cancellationToken.IsCancellationRequested))
        {
            return new(null, MarketPriceError.Unavailable, status);
        }
        catch (Exception error) when (error is JsonException or InvalidOperationException or KeyNotFoundException or FormatException
            or ArgumentOutOfRangeException or IndexOutOfRangeException)
        {
            return new(null, MarketPriceError.InvalidResponse, status);
        }
    }

    private static MarketPriceResult Read(string symbol, JsonElement root)
    {
        if (root.TryGetProperty("error", out var problem))
        {
            // Errors arrive with status 200.
            return new(null, problem.GetString()?.Contains(symbol, StringComparison.Ordinal) == true
                ? MarketPriceError.UnknownSymbol : MarketPriceError.Unavailable);
        }

        if (root.GetProperty("info").GetProperty(symbol).GetProperty("currency").GetString() != "USD") { return new(null, MarketPriceError.InvalidResponse); }
        var times = root.GetProperty("xSeries").GetProperty(symbol);
        var prices = root.GetProperty("hloc").GetProperty(symbol);
        var volumes = root.GetProperty("vl").GetProperty(symbol);
        int count = times.GetArrayLength();
        if (prices.GetArrayLength() != count || volumes.GetArrayLength() != count) { return new(null, MarketPriceError.InvalidResponse); }

        var closes = new SortedDictionary<DateOnly, decimal>();
        for (int i = 0; i < count; i++)
        {
            // High, low, open, close.
            var row = prices[i];
            decimal high = row[0].GetDecimal(), low = row[1].GetDecimal(), close = row[3].GetDecimal();
            if (close <= 0m || low > close || high < close || row.GetArrayLength() != 4) { return new(null, MarketPriceError.InvalidResponse); }
            var day = Day(times[i].GetInt64());
            // Weekend rows are trading at night, and a row without any trade repeats an older price on a holiday.
            if (day.DayOfWeek is DayOfWeek.Saturday or DayOfWeek.Sunday || (high == low && volumes[i].GetDecimal() == 0m)) { continue; }
            closes[day] = decimal.Round(close, 12);
        }

        return new(closes.Select(item => new MarketClose { Symbol = symbol, Day = item.Key, CloseUsd = item.Value }).ToList());
    }

    // A day starts at midnight in Moscow, which is 20:00 or 21:00 in UTC on the day before.
    private static DateOnly Day(long seconds) => DateOnly.FromDateTime(DateTimeOffset.FromUnixTimeSeconds(seconds).UtcDateTime.AddHours(4));
}
