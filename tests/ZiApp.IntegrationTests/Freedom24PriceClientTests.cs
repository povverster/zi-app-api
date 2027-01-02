using System.Net;
using System.Text;

using ZiApp.Application.MarketData;
using ZiApp.Domain.MarketData;
using ZiApp.Infrastructure.MarketData;

namespace ZiApp.IntegrationTests;

public sealed class Freedom24PriceClientTests
{
    private static readonly DateOnly From = new(2025, 3, 7);

    [Fact]
    public async Task AsksForOneSymbolAndReadsTheClosesOfTradingDays()
    {
        // Invented prices. Friday, a night session on Sunday, a holiday that repeats the price, and a day with a single trade.
        var source = new Source(Answer(
            ("2025-03-06T21:00:00Z", "[11, 9, 9.5, 10.25]", 500), ("2025-03-08T21:00:00Z", "[11, 10, 10.5, 10.75]", 3),
            ("2025-03-09T21:00:00Z", "[10.25, 10.25, 10.25, 10.25]", 0), ("2025-03-10T21:00:00Z", "[12, 12, 12, 12]", 1)));
        var result = await FetchAsync(source);

        Assert.Equal((null, 200), (result.Error, result.HttpStatus));
        Assert.Equal([(From, 10.25m), (new DateOnly(2025, 3, 11), 12m)], result.Closes!.Select(item => (item.Day, item.CloseUsd)));
        Assert.All(result.Closes!, item => Assert.Equal("DEMO.US", item.Symbol));
        Assert.Equal((HttpMethod.Post, Freedom24PriceClient.Source), (source.Method, source.Uri));
        Assert.Equal("""{"id":"DEMO.US","timeframe":1440,"date_from":"2025-03-07 00:00","date_to":"2025-03-07 00:00","count":-1,"intervalMode":"ClosedRay"}""",
            source.Body);
    }

    [Theory]
    // Before November 2014 Moscow was four hours ahead of UTC.
    [InlineData("2014-10-01T20:00:00Z", 2014, 10, 2)]
    [InlineData("2025-07-01T21:00:00Z", 2025, 7, 2)]
    public async Task ADayStartsAtMidnightInMoscow(string time, int year, int month, int day)
    {
        var result = await FetchAsync(new(Answer((time, "[11, 9, 9.5, 10]", 5))));
        Assert.Equal(new DateOnly(year, month, day), Assert.Single(result.Closes!).Day);
    }

    [Theory]
    [InlineData("""{"error":"Failed to find instruments by tickers: DEMO.US","code":0}""", MarketPriceError.UnknownSymbol)]
    [InlineData("""{"error":"Too many requests","code":5}""", MarketPriceError.Unavailable)]
    [InlineData("""{"hloc":{}}""", MarketPriceError.InvalidResponse)]
    [InlineData("<html></html>", MarketPriceError.InvalidResponse)]
    [InlineData("[]", MarketPriceError.InvalidResponse)]
    public async Task AnUnexpectedAnswerGivesNoPrices(string answer, MarketPriceError error)
    {
        var result = await FetchAsync(new(answer));
        Assert.Equal((null, error, 200), (result.Closes, result.Error, result.HttpStatus));
    }

    [Theory]
    [InlineData("[11, 9, 9.5]")]
    [InlineData("[11, 9, 9.5, 12]")]
    [InlineData("[11, 9, 9.5, 8]")]
    [InlineData("[0, 0, 0, 0]")]
    [InlineData("""["11", 9, 9.5, 10]""")]
    public async Task OneWrongPriceRejectsTheWholeAnswer(string row)
    {
        var result = await FetchAsync(new(Answer(("2025-03-06T21:00:00Z", "[11, 9, 9.5, 10]", 5), ("2025-03-09T21:00:00Z", row, 5))));
        Assert.Equal(MarketPriceError.InvalidResponse, result.Error);
    }

    [Fact]
    public async Task APriceInAnotherCurrencyIsRejected()
    {
        var result = await FetchAsync(new(Answer(("2025-03-06T21:00:00Z", "[11, 9, 9.5, 10]", 5)).Replace("USD", "EUR", StringComparison.Ordinal)));
        Assert.Equal(MarketPriceError.InvalidResponse, result.Error);
    }

    [Theory]
    [InlineData(HttpStatusCode.Forbidden)]
    [InlineData(HttpStatusCode.TooManyRequests)]
    [InlineData(HttpStatusCode.BadGateway)]
    public async Task ARefusedRequestIsReported(HttpStatusCode status)
    {
        var source = new Source("<title>Attention Required!</title>", status);
        var result = await FetchAsync(source);
        Assert.Equal((MarketPriceError.Unavailable, (int)status), (result.Error, result.HttpStatus));
        Assert.Equal(1, source.Requests);
    }

    [Fact]
    public async Task NoAnswerHasNoStatus()
    {
        var result = await FetchAsync(new("") { Fails = true });
        Assert.Equal((MarketPriceError.Unavailable, (int?)null), (result.Error, result.HttpStatus));
    }

    private static async Task<MarketPriceResult> FetchAsync(Source source)
    {
        using var client = new HttpClient(source);
        return await new Freedom24PriceClient(client).FetchAsync("DEMO.US", From, CancellationToken.None);
    }

    private static string Answer(params (string Time, string Row, int Volume)[] rows)
    {
        string times = string.Join(',', rows.Select(row => DateTimeOffset.Parse(row.Time, System.Globalization.CultureInfo.InvariantCulture).ToUnixTimeSeconds()));
        return "{\"hloc\":{\"DEMO.US\":[" + string.Join(',', rows.Select(row => row.Row)) + "]},\"vl\":{\"DEMO.US\":["
            + string.Join(',', rows.Select(row => row.Volume)) + "]},\"xSeries\":{\"DEMO.US\":[" + times
            + "]},\"info\":{\"DEMO.US\":{\"currency\":\"USD\"}}}";
    }

    private sealed class Source(string answer, HttpStatusCode status = HttpStatusCode.OK) : HttpMessageHandler
    {
        public bool Fails { get; init; }
        public int Requests { get; private set; }
        public HttpMethod? Method { get; private set; }
        public Uri? Uri { get; private set; }
        public string? Body { get; private set; }

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            Requests++;
            if (Fails) { throw new HttpRequestException("No connection."); }
            (Method, Uri, Body) = (request.Method, request.RequestUri, await request.Content!.ReadAsStringAsync(cancellationToken));
            return new(status) { Content = new StringContent(answer, Encoding.UTF8, "application/json") };
        }
    }
}
