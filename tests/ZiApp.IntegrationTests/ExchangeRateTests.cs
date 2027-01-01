using System.Globalization;
using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using System.Text.Json.Serialization;

using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;

using ZiApp.Application.Accounts;
using ZiApp.Application.ExchangeRates;
using ZiApp.Application.Portfolios;
using ZiApp.Application.Trading;
using ZiApp.Domain.Accounts;
using ZiApp.Domain.ExchangeRates;
using ZiApp.Domain.Instruments;
using ZiApp.Domain.Portfolios;
using ZiApp.Domain.Transactions;
using ZiApp.Infrastructure.ExchangeRates;
using ZiApp.Infrastructure.Persistence;

namespace ZiApp.IntegrationTests;

public sealed class ExchangeRateTests(ApiFixture fixture) : IClassFixture<ApiFixture>
{
    private static int s_daySequence;
    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web)
    {
        Converters = { new JsonStringEnumConverter() },
    };

    [Theory]
    [InlineData("GET", "/api/exchange-rates/usd/2025-01-05")]
    [InlineData("POST", "/api/exchange-rates/usd/2025-01-05/fetch")]
    [InlineData("GET", "/api/portfolios/00000000-0000-0000-0000-000000000001/trades/00000000-0000-0000-0000-000000000002/exchange-rate")]
    [InlineData("POST", "/api/portfolios/00000000-0000-0000-0000-000000000001/trades/00000000-0000-0000-0000-000000000002/exchange-rate/resolve")]
    [InlineData("GET", "/api/portfolios/00000000-0000-0000-0000-000000000001/trades/exchange-rates/pending")]
    [InlineData("POST", "/api/portfolios/00000000-0000-0000-0000-000000000001/trades/exchange-rates/resolve-pending")]
    [InlineData("GET", "/api/portfolios/00000000-0000-0000-0000-000000000001/dividends/exchange-rates/pending")]
    [InlineData("POST", "/api/portfolios/00000000-0000-0000-0000-000000000001/dividends/exchange-rates/resolve-pending")]
    public async Task AnonymousRequestsAreRejected(string method, string path)
    {
        using var request = new HttpRequestMessage(new HttpMethod(method), path);
        using var response = await fixture.Client.SendAsync(request);
        Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
    }

    [Fact]
    public async Task ResolutionPreservesBrokerDateAndProvenanceAndIsIdempotent()
    {
        using TestApp app = App();
        using Actor actor = await ActorAsync(app);
        var seed = await SeedAsync(actor, app.Day);
        using var pending = await actor.Client.GetAsync(seed.Path);
        Assert.Equal("Pending", (await ReadAsync<TradeRateDetails>(pending)).Status);
        Assert.Equal(0, app.Handler.Calls);
        using var resolve = await actor.PostAsync(seed.Path + "/resolve", new { date = "2000-01-01", exchangeRateId = Guid.CreateVersion7() });
        var selected = await ReadAsync<TradeRateDetails>(resolve);
        Assert.Equal(app.Day, selected.SelectedDate);
        Assert.Equal("Resolved", selected.Status);
        Assert.Equal(actor.Id, selected.ResolvedByAccountId);
        Assert.Equal(TradeRatePolicy.Version, selected.PolicyVersion);
        Assert.False(selected.IsTaxReady);
        Assert.NotNull(selected.Rate);
        Assert.Equal("42.0385", selected.Rate.RateToUah);
        Assert.Equal(app.Day, selected.Rate.EffectiveDate);
        Assert.Equal(NbuRateSource.AttributionUrl, selected.Rate.AttributionUrl);
        Assert.NotNull(selected.Rate.ResponseSha256);
        Assert.NotNull(selected.ResolvedAtUtc);
        Assert.Equal(1, app.Handler.Calls);
        using var retry = await actor.PostAsync(seed.Path + "/resolve");
        Assert.Equal(selected, await ReadAsync<TradeRateDetails>(retry));
        using var get = await actor.Client.GetAsync(seed.Path);
        Assert.Equal(selected, await ReadAsync<TradeRateDetails>(get));
        using var tradeResponse = await actor.Client.GetAsync($"/api/portfolios/{seed.PortfolioId}/trades/{seed.TradeId}");
        var trade = await ReadAsync<TradeDetails>(tradeResponse);
        Assert.Equal("Resolved", trade.RateStatus);
        Assert.Equal("1.25", trade.Quantity);
        Assert.Equal(seed.Original, trade.ExecutedAtOriginal);
        Assert.Equal(app.Day.AddDays(1), DateOnly.FromDateTime(trade.ExecutedAtUtc.UtcDateTime));
        using var cached = await actor.Client.GetAsync(app.RatePath);
        Assert.Equal(selected.Rate, await ReadAsync<ExchangeRateDetails>(cached));
        app.Handler.Reply = _ => throw new InvalidOperationException("A cache hit must not call NBU.");
        using var fetchedAgain = await actor.PostAsync(app.RatePath + "/fetch");
        Assert.Equal(selected.Rate, await ReadAsync<ExchangeRateDetails>(fetchedAgain));
        await using var scope = fixture.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
        var stored = await db.ExchangeRates.SingleAsync(item => item.Id == selected.Rate.Id);
        Assert.Equal(NbuRateClientTests.Payload(app.Day), stored.RawResponseJson);
    }

    [Fact]
    public async Task LegacyUnlinkedTradeUsesStoredDateWithoutConversion()
    {
        using TestApp app = App();
        using Actor actor = await ActorAsync(app);
        var seed = await SeedAsync(actor, app.Day, legacy: true);
        using var resolve = await actor.PostAsync(seed.Path + "/resolve");
        var selected = await ReadAsync<TradeRateDetails>(resolve);
        Assert.Equal(app.Day, selected.SelectedDate);
        Assert.Equal(TradeRatePolicy.LegacyVersion, selected.PolicyVersion);
    }

    [Theory]
    [InlineData(AccountRole.User)]
    [InlineData(AccountRole.SuperAdmin)]
    public async Task ForeignAndMissingTradesCannotBeReadOrResolved(AccountRole role)
    {
        using TestApp app = App();
        using Actor owner = await ActorAsync(app);
        using Actor stranger = await ActorAsync(app, role);
        HttpStatusCode denied = role == AccountRole.SuperAdmin ? HttpStatusCode.Forbidden : HttpStatusCode.NotFound;
        var seed = await SeedAsync(owner, app.Day);
        using var read = await stranger.Client.GetAsync(seed.Path);
        Assert.Equal(denied, read.StatusCode);
        using var resolve = await stranger.PostAsync(seed.Path + "/resolve");
        Assert.Equal(denied, resolve.StatusCode);
        using var missing = await owner.PostAsync($"/api/portfolios/{seed.PortfolioId}/trades/{Guid.CreateVersion7()}/exchange-rate/resolve");
        Assert.Equal(HttpStatusCode.NotFound, missing.StatusCode);
        Assert.Equal(0, app.Handler.Calls);
    }

    [Theory]
    [InlineData("")]
    [InlineData("invalid")]
    public async Task MutationsRequireCsrf(string token)
    {
        using TestApp app = App();
        using Actor actor = await ActorAsync(app);
        var seed = await SeedAsync(actor, app.Day);
        using var fetch = await actor.PostAsync(app.RatePath + "/fetch", token: token);
        using var resolve = await actor.PostAsync(seed.Path + "/resolve", token: token);
        Assert.Equal(HttpStatusCode.BadRequest, fetch.StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, resolve.StatusCode);
        Assert.Equal(0, app.Handler.Calls);
    }

    [Fact]
    public async Task DisabledAccountCannotReadFetchOrResolve()
    {
        using TestApp app = App();
        using Actor actor = await ActorAsync(app);
        var seed = await SeedAsync(actor, app.Day);
        await using (var scope = fixture.Services.CreateAsyncScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
            (await db.UserAccounts.SingleAsync(item => item.Id == actor.Id)).Deactivate();
            await db.SaveChangesAsync();
        }

        using var get = await actor.Client.GetAsync(app.RatePath);
        using var trade = await actor.Client.GetAsync(seed.Path);
        using var fetch = await actor.PostAsync(app.RatePath + "/fetch");
        using var resolve = await actor.PostAsync(seed.Path + "/resolve");
        foreach (var response in new[] { get, trade, fetch, resolve }) { Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode); }
        Assert.Equal(0, app.Handler.Calls);
    }

    [Theory]
    [InlineData("[]", 404)]
    [InlineData("not json", 502)]
    [InlineData("unavailable", 503)]
    public async Task UpstreamFailureDoesNotAssignOrCacheRates(string body, int status)
    {
        using TestApp app = App();
        app.Handler.Reply = _ => Task.FromResult(body == "unavailable"
            ? new HttpResponseMessage(HttpStatusCode.ServiceUnavailable) : NbuRateClientTests.Response(body));
        using Actor actor = await ActorAsync(app);
        var seed = await SeedAsync(actor, app.Day);
        using var resolve = await actor.PostAsync(seed.Path + "/resolve");
        Assert.Equal((HttpStatusCode)status, resolve.StatusCode);
        using var get = await actor.Client.GetAsync(seed.Path);
        Assert.Equal("Pending", (await ReadAsync<TradeRateDetails>(get)).Status);
        using var cached = await actor.Client.GetAsync(app.RatePath);
        Assert.Equal(HttpStatusCode.NotFound, cached.StatusCode);
    }

    [Theory]
    [InlineData("1996-09-01")]
    [InlineData("2999-01-01")]
    [InlineData("2025-02-30")]
    public async Task InvalidAndFutureDatesAreRejected(string date)
    {
        using TestApp app = App();
        using Actor actor = await ActorAsync(app);
        using var response = await actor.PostAsync($"/api/exchange-rates/usd/{date}/fetch");
        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        Assert.Equal(0, app.Handler.Calls);
    }

    [Fact]
    public async Task ConcurrentResolutionKeepsOneCacheRecordAndOneAssignment()
    {
        using TestApp app = App();
        using Actor actor = await ActorAsync(app);
        var seed = await SeedAsync(actor, app.Day);
        var responses = await Task.WhenAll(actor.PostAsync(seed.Path + "/resolve"), actor.PostAsync(seed.Path + "/resolve"));
        try
        {
            var first = await ReadAsync<TradeRateDetails>(responses[0]);
            Assert.Equal(first, await ReadAsync<TradeRateDetails>(responses[1]));
        }
        finally { foreach (var response in responses) { response.Dispose(); } }
        await using var scope = fixture.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
        Assert.Equal(1, await db.ExchangeRates.CountAsync(item => item.Source == NbuRateSource.Key && item.EffectiveDate == app.Day));
    }

    [Fact]
    public async Task ExistingRateLinksArePreservedAndNotRelabeledAsVerified()
    {
        using TestApp app = App();
        using Actor actor = await ActorAsync(app);
        var seed = await SeedAsync(actor, app.Day, legacy: true, linked: true);
        using var resolve = await actor.PostAsync(seed.Path + "/resolve");
        Assert.Equal(HttpStatusCode.Conflict, resolve.StatusCode);
        using var get = await actor.Client.GetAsync(seed.Path);
        var existing = await ReadAsync<TradeRateDetails>(get);
        Assert.Equal("LinkedUnverified", existing.Status);
        Assert.NotNull(existing.Rate);
        Assert.Equal("39.25", existing.Rate.RateToUah);
        Assert.Null(existing.Rate.ResponseSha256);
        Assert.Null(existing.PolicyVersion);
        Assert.Equal(0, app.Handler.Calls);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task ChangesDuringNbuFetchAreRecheckedUnderPortfolioLock(bool archive)
    {
        using TestApp app = App();
        using Actor actor = await ActorAsync(app);
        var seed = await SeedAsync(actor, app.Day);
        var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        app.Handler.Reply = async _ =>
        {
            entered.SetResult();
            await release.Task;
            return NbuRateClientTests.Response(NbuRateClientTests.Payload(app.Day));
        };
        Task<HttpResponseMessage> resolution = actor.PostAsync(seed.Path + "/resolve");
        try
        {
            await entered.Task.WaitAsync(TimeSpan.FromSeconds(3));
            if (archive)
            {
                using var response = await actor.PostAsync($"/api/portfolios/{seed.PortfolioId}/archive");
                response.EnsureSuccessStatusCode();
            }
            else
            {
                var input = new TradeInput(seed.InstrumentId, TradeSide.Buy, seed.Original!, "1.25", "90", "1");
                using var response = await actor.PostAsync($"/api/portfolios/{seed.PortfolioId}/trades/{seed.TradeId}/corrections",
                    new CorrectTradeInput(input, "Corrected during rate retrieval"));
                response.EnsureSuccessStatusCode();
            }
        }
        finally { release.TrySetResult(); }
        using var result = await resolution;
        Assert.Equal(HttpStatusCode.Conflict, result.StatusCode);
        using var original = await actor.Client.GetAsync(seed.Path);
        Assert.Equal("Pending", (await ReadAsync<TradeRateDetails>(original)).Status);
    }

    [Fact]
    public async Task ArchivedReadsWorkButResolutionWaitsForRestore()
    {
        using TestApp app = App();
        using Actor actor = await ActorAsync(app);
        var seed = await SeedAsync(actor, app.Day);
        using var archive = await actor.PostAsync($"/api/portfolios/{seed.PortfolioId}/archive");
        archive.EnsureSuccessStatusCode();
        using var read = await actor.Client.GetAsync(seed.Path);
        Assert.Equal("Pending", (await ReadAsync<TradeRateDetails>(read)).Status);
        using var blocked = await actor.PostAsync(seed.Path + "/resolve");
        Assert.Equal(HttpStatusCode.Conflict, blocked.StatusCode);
        Assert.Equal(0, app.Handler.Calls);
        using var restore = await actor.PostAsync($"/api/portfolios/{seed.PortfolioId}/restore");
        restore.EnsureSuccessStatusCode();
        using var resolved = await actor.PostAsync(seed.Path + "/resolve");
        Assert.Equal("Resolved", (await ReadAsync<TradeRateDetails>(resolved)).Status);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task CacheInsertRaceKeepsFirstResponseAndRejectsDifferentValues(bool conflict)
    {
        using TestApp app = App();
        using Actor actor = await ActorAsync(app);
        using var fetch = await actor.PostAsync(app.RatePath + "/fetch");
        var original = await ReadAsync<ExchangeRateDetails>(fetch);
        await using var scope = fixture.Services.CreateAsyncScope();
        var repository = scope.ServiceProvider.GetRequiredService<IExchangeRateRepository>();
        var candidate = new ExchangeRate(Guid.CreateVersion7(), "USD", app.Day, conflict ? 43m : 42.0385m,
            NbuRateSource.Key, DateTimeOffset.UtcNow, original.CalculationDate, original.SourceUrl,
            original.ResponseSha256, NbuRateClientTests.Payload(app.Day));
        var result = await repository.CacheAsync(candidate, CancellationToken.None);
        if (conflict)
        {
            Assert.Null(result.Value);
            Assert.Equal(RateError.RateConflict, result.Error);
        }
        else
        {
            Assert.Equal(original.Id, Assert.IsType<ExchangeRate>(result.Value).Id);
        }
        Assert.Equal(original, ExchangeRateDetails.From(Assert.IsType<ExchangeRate>(await repository.FindAsync(app.Day, CancellationToken.None))));
    }

    [Fact]
    public async Task CorrectionPreservesResolvedOriginalAndStartsReplacementPending()
    {
        using TestApp app = App();
        using Actor actor = await ActorAsync(app);
        var seed = await SeedAsync(actor, app.Day);
        using var resolve = await actor.PostAsync(seed.Path + "/resolve");
        var original = await ReadAsync<TradeRateDetails>(resolve);
        var input = new TradeInput(seed.InstrumentId, TradeSide.Buy, seed.Original!, "1.25", "90", "1");
        using var correction = await actor.PostAsync($"/api/portfolios/{seed.PortfolioId}/trades/{seed.TradeId}/corrections",
            new CorrectTradeInput(input, "Correct broker price after rate resolution"));
        var replacement = await ReadAsync<TradeDetails>(correction);
        Assert.Equal("Pending", replacement.RateStatus);
        Assert.Null(replacement.ExchangeRateId);
        using var read = await actor.Client.GetAsync(seed.Path);
        Assert.Equal(original, await ReadAsync<TradeRateDetails>(read));
        using var blocked = await actor.PostAsync(seed.Path + "/resolve");
        Assert.Equal(HttpStatusCode.Conflict, blocked.StatusCode);
        using var current = await actor.PostAsync($"/api/portfolios/{seed.PortfolioId}/trades/{replacement.Id}/exchange-rate/resolve");
        Assert.Equal(original.Rate, (await ReadAsync<TradeRateDetails>(current)).Rate);
        Assert.Equal(1, app.Handler.Calls);
    }

    [Fact]
    public async Task PendingRatesAreResolvedTogetherOncePerDate()
    {
        using TestApp app = App();
        using Actor actor = await ActorAsync(app);
        DateOnly day = BulkDays(app);
        // Two trades share a date, and NBU has no rate for the last date.
        app.Handler.Reply = request => Task.FromResult(NbuRateClientTests.Response(
            Requested(request) == day.AddDays(3) ? "[]" : NbuRateClientTests.Payload(Requested(request))));
        var seed = await SeedAsync(actor, day);
        var second = await AddTradeAsync(seed, day);
        var legacy = await AddTradeAsync(seed, day.AddDays(1), legacy: true);
        var replaced = await AddTradeAsync(seed, day.AddDays(2), superseded: true);
        var missing = await AddTradeAsync(seed, day.AddDays(3));
        Assert.Equal(4, await PendingAsync(actor, seed.PortfolioId));
        Assert.Equal(0, app.Handler.Calls);

        var result = await ResolvePendingAsync(actor, seed.PortfolioId, null);
        Assert.Equal((3, 1, (DateOnly?)null), (result.Resolved, result.Pending, result.NextAfter));
        Assert.Equal([day.AddDays(3)], result.MissingDates);
        Assert.Equal(3, app.Handler.Calls);
        Assert.Equal(1, await PendingAsync(actor, seed.PortfolioId));

        var first = await RateAsync(actor, seed);
        Assert.Equal(("Resolved", day, actor.Id), (first.Status, first.SelectedDate, first.ResolvedByAccountId));
        Assert.Equal(TradeRatePolicy.Version, first.PolicyVersion);
        Assert.Equal(first.Rate, (await RateAsync(actor, second)).Rate);
        var older = await RateAsync(actor, legacy);
        Assert.Equal((day.AddDays(1), TradeRatePolicy.LegacyVersion), (older.SelectedDate, older.PolicyVersion));
        Assert.Equal("Pending", (await RateAsync(actor, replaced)).Status);
        Assert.Equal("Pending", (await RateAsync(actor, missing)).Status);

        // A repeat changes nothing and asks only for the date that is still missing.
        var repeat = await ResolvePendingAsync(actor, seed.PortfolioId, null);
        Assert.Equal((0, 1), (repeat.Resolved, repeat.Pending));
        Assert.Equal(4, app.Handler.Calls);
        Assert.Equal(first, await RateAsync(actor, seed));
    }

    [Fact]
    public async Task ManyPendingDatesContinueAfterTheLastFinishedDate()
    {
        using TestApp app = App();
        using Actor actor = await ActorAsync(app);
        DateOnly day = BulkDays(app);
        var seed = await SeedAsync(actor, day);
        for (int offset = 1; offset <= ExchangeRateService.DatesPerCall; offset++)
        {
            await AddTradeAsync(seed, day.AddDays(offset));
        }

        // A date that NBU answers badly is skipped and does not stop the later ones.
        app.Handler.Reply = request => Task.FromResult(NbuRateClientTests.Response(
            Requested(request) == day ? "not json" : NbuRateClientTests.Payload(Requested(request))));
        var first = await ResolvePendingAsync(actor, seed.PortfolioId, null);
        DateOnly last = day.AddDays(ExchangeRateService.DatesPerCall - 1);
        Assert.Equal((ExchangeRateService.DatesPerCall - 1, 2, (DateOnly?)last), (first.Resolved, first.Pending, first.NextAfter));
        Assert.Equal([day], first.MissingDates);
        var second = await ResolvePendingAsync(actor, seed.PortfolioId, first.NextAfter);
        Assert.Equal((1, 1, (DateOnly?)null), (second.Resolved, second.Pending, second.NextAfter));
        Assert.Empty(second.MissingDates);
        Assert.Equal(ExchangeRateService.DatesPerCall + 1, app.Handler.Calls);
    }

    [Fact]
    public async Task NbuOutageKeepsTheRatesFoundBeforeIt()
    {
        using TestApp app = App();
        using Actor actor = await ActorAsync(app);
        DateOnly day = BulkDays(app);
        var seed = await SeedAsync(actor, day);
        var later = await AddTradeAsync(seed, day.AddDays(1));
        app.Handler.Reply = request => Task.FromResult(Requested(request) == day
            ? NbuRateClientTests.Response(NbuRateClientTests.Payload(day)) : new HttpResponseMessage(HttpStatusCode.BadRequest));
        var first = await ResolvePendingAsync(actor, seed.PortfolioId, null);
        Assert.Equal((1, 1, (DateOnly?)day), (first.Resolved, first.Pending, first.NextAfter));
        Assert.Empty(first.MissingDates);
        using var failed = await actor.PostAsync(PendingPath(seed.PortfolioId, "resolve-pending"), new { after = first.NextAfter });
        Assert.Equal(HttpStatusCode.ServiceUnavailable, failed.StatusCode);
        Assert.Equal("Resolved", (await RateAsync(actor, seed)).Status);
        Assert.Equal("Pending", (await RateAsync(actor, later)).Status);
    }

    [Fact]
    public async Task PendingRatesNeedTheOwnerCsrfAndAnActivePortfolio()
    {
        using TestApp app = App();
        using Actor actor = await ActorAsync(app);
        using Actor stranger = await ActorAsync(app);
        var seed = await SeedAsync(actor, app.Day);
        string path = PendingPath(seed.PortfolioId, "resolve-pending");
        using var foreignCount = await stranger.Client.GetAsync(PendingPath(seed.PortfolioId, "pending"));
        Assert.Equal(HttpStatusCode.NotFound, foreignCount.StatusCode);
        using var foreign = await stranger.PostAsync(path, new { });
        Assert.Equal(HttpStatusCode.NotFound, foreign.StatusCode);
        using var unprotected = await actor.PostAsync(path, new { }, string.Empty);
        Assert.Equal(HttpStatusCode.BadRequest, unprotected.StatusCode);
        using var archive = await actor.PostAsync($"/api/portfolios/{seed.PortfolioId}/archive");
        archive.EnsureSuccessStatusCode();
        using var archived = await actor.PostAsync(path, new { });
        Assert.Equal(HttpStatusCode.Conflict, archived.StatusCode);
        Assert.Equal(1, await PendingAsync(actor, seed.PortfolioId));
        Assert.Equal(0, app.Handler.Calls);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task ChangesDuringTheBulkFetchAreRechecked(bool archive)
    {
        using TestApp app = App();
        using Actor actor = await ActorAsync(app);
        var seed = await SeedAsync(actor, app.Day);
        app.Handler.Reply = async _ =>
        {
            using var response = archive
                ? await actor.PostAsync($"/api/portfolios/{seed.PortfolioId}/archive")
                : await actor.PostAsync($"/api/portfolios/{seed.PortfolioId}/trades/{seed.TradeId}/corrections", new CorrectTradeInput(
                    new TradeInput(seed.InstrumentId, TradeSide.Buy, seed.Original!, "1.25", "90", "1"), "Corrected during rate retrieval"));
            response.EnsureSuccessStatusCode();
            return NbuRateClientTests.Response(NbuRateClientTests.Payload(app.Day));
        };
        using var result = await actor.PostAsync(PendingPath(seed.PortfolioId, "resolve-pending"), new { });
        if (archive)
        {
            Assert.Equal(HttpStatusCode.Conflict, result.StatusCode);
        }
        else
        {
            // The replacement keeps the broker date, so it receives the rate instead of the original.
            var resolved = await ReadAsync<ResolvePendingRatesResult>(result);
            Assert.Equal((1, 0), (resolved.Resolved, resolved.Pending));
        }

        Assert.Equal("Pending", (await RateAsync(actor, seed)).Status);
    }

    [Fact]
    public async Task DividendsGetTheRatesOfTheirDaysInSteps()
    {
        using TestApp app = App();
        using Actor actor = await ActorAsync(app);
        using Actor stranger = await ActorAsync(app);
        DateOnly day = BulkDays(app);
        // More days than one call handles. Two dividends share the first day, and NBU has no rate for the second.
        Guid portfolio = await SeedDividendsAsync(actor, [day, .. Enumerable.Range(0, ExchangeRateService.DatesPerCall + 1).Select(day.AddDays)]);
        app.Handler.Reply = request => Task.FromResult(NbuRateClientTests.Response(
            Requested(request) == day.AddDays(1) ? "[]" : NbuRateClientTests.Payload(Requested(request))));
        string path = $"/api/portfolios/{portfolio}/dividends", rates = path + "/exchange-rates/";
        const int total = ExchangeRateService.DatesPerCall + 2;
        using var count = await actor.Client.GetAsync(rates + "pending");
        Assert.Equal(total, (await ReadAsync<PendingRateCount>(count)).Pending);
        Assert.Equal(0, app.Handler.Calls);

        using var first = await actor.PostAsync(rates + "resolve-pending", new { after = (DateOnly?)null });
        var step = await ReadAsync<ResolvePendingRatesResult>(first);
        Assert.Equal((total - 2, 2, (DateOnly?)day.AddDays(ExchangeRateService.DatesPerCall - 1)), (step.Resolved, step.Pending, step.NextAfter));
        Assert.Equal([day.AddDays(1)], step.MissingDates);
        using var second = await actor.PostAsync(rates + "resolve-pending", new { after = step.NextAfter });
        step = await ReadAsync<ResolvePendingRatesResult>(second);
        Assert.Equal((1, 1, (DateOnly?)null), (step.Resolved, step.Pending, step.NextAfter));

        using var response = await actor.Client.GetAsync(path);
        var dividends = await ReadAsync<DividendOverview>(response);
        Assert.Null(dividends.Total.BeforeTaxUah);
        // 10 before tax at 42.0385.
        Assert.Equal(("42.0385", "420.385"), (dividends.Payments[0].RateToUah, dividends.Payments[0].BeforeTaxUah));

        using var foreign = await stranger.PostAsync(rates + "resolve-pending", new { });
        Assert.Equal(HttpStatusCode.NotFound, foreign.StatusCode);
        using var foreignCount = await stranger.Client.GetAsync(rates + "pending");
        Assert.Equal(HttpStatusCode.NotFound, foreignCount.StatusCode);
        using var unprotected = await actor.PostAsync(rates + "resolve-pending", new { }, string.Empty);
        Assert.Equal(HttpStatusCode.BadRequest, unprotected.StatusCode);
    }

    [Fact]
    public async Task DividendRatesAreAlsoAvailableForAnArchivedPortfolioAndAfterAnOutage()
    {
        using TestApp app = App();
        using Actor actor = await ActorAsync(app);
        Guid portfolio = await SeedDividendsAsync(actor, [app.Day]);
        using var archive = await actor.PostAsync($"/api/portfolios/{portfolio}/archive");
        archive.EnsureSuccessStatusCode();
        string path = $"/api/portfolios/{portfolio}/dividends/exchange-rates/resolve-pending";
        var reply = app.Handler.Reply;
        app.Handler.Reply = _ => Task.FromResult(new HttpResponseMessage(HttpStatusCode.BadRequest));
        using var outage = await actor.PostAsync(path, new { });
        Assert.Equal(HttpStatusCode.ServiceUnavailable, outage.StatusCode);
        app.Handler.Reply = reply;
        using var resolved = await actor.PostAsync(path, new { });
        var result = await ReadAsync<ResolvePendingRatesResult>(resolved);
        Assert.Equal((1, 0), (result.Resolved, result.Pending));
    }

    private async Task<Guid> SeedDividendsAsync(Actor actor, IReadOnlyList<DateOnly> days)
    {
        var portfolio = new Portfolio(Guid.CreateVersion7(), actor.Id, Guid.CreateVersion7().ToString(), "USD", DateTimeOffset.UtcNow);
        var statement = new PortfolioCashStatement { PortfolioId = portfolio.Id, Revision = 1, OpeningUsd = 0m, OpeningAtUtc = new(days[0].AddDays(-1).ToDateTime(default), TimeSpan.Zero) };
        foreach (var day in days)
        {
            // Late in the evening of a broker in New York, so the UTC day is already the next one.
            string original = string.Create(CultureInfo.InvariantCulture, $"{day:yyyy-MM-dd}T23:30:00-05:00");
            statement.Movements.Add(new()
            {
                StatementId = statement.Id, Line = statement.Movements.Count + 1, Kind = CashMovementKind.NetDividend, AmountUsd = 8.5m, DeductedUsd = 1.5m,
                EffectiveAtOriginal = original, EffectiveAtUtc = DateTimeOffset.Parse(original, CultureInfo.InvariantCulture).ToUniversalTime(),
            });
        }

        await using var scope = fixture.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
        db.AddRange(portfolio, statement);
        await db.SaveChangesAsync();
        return portfolio.Id;
    }

    // Each bulk test owns a separate range of dates, away from the single-date tests.
    private static DateOnly BulkDays(TestApp app) => new DateOnly(2000, 1, 1).AddDays((app.Day.DayNumber - new DateOnly(2021, 1, 1).DayNumber) * 20);

    private static DateOnly Requested(HttpRequestMessage request) => DateOnly.ParseExact(
        request.RequestUri!.Query.Split("start=")[1][..8], "yyyyMMdd", CultureInfo.InvariantCulture);

    private static string PendingPath(Guid portfolioId, string action) => $"/api/portfolios/{portfolioId}/trades/exchange-rates/{action}";

    private static async Task<int> PendingAsync(Actor actor, Guid portfolioId)
    {
        using var response = await actor.Client.GetAsync(PendingPath(portfolioId, "pending"));
        return (await ReadAsync<PendingRateCount>(response)).Pending;
    }

    private static async Task<ResolvePendingRatesResult> ResolvePendingAsync(Actor actor, Guid portfolioId, DateOnly? after)
    {
        using var response = await actor.PostAsync(PendingPath(portfolioId, "resolve-pending"), new { after });
        return await ReadAsync<ResolvePendingRatesResult>(response);
    }

    private static async Task<TradeRateDetails> RateAsync(Actor actor, Seed seed)
    {
        using var response = await actor.Client.GetAsync(seed.Path);
        return await ReadAsync<TradeRateDetails>(response);
    }

    private async Task<Seed> AddTradeAsync(Seed seed, DateOnly day, bool legacy = false, bool superseded = false)
    {
        string original = string.Create(CultureInfo.InvariantCulture, $"{day:yyyy-MM-dd}T12:00:00-05:00");
        var trade = new InvestmentTransaction(Guid.CreateVersion7(), seed.PortfolioId, seed.InstrumentId, null, TradeSide.Buy,
            DateTimeOffset.Parse(original, CultureInfo.InvariantCulture).ToUniversalTime(), 2m, 50m, 1m,
            executedAtOriginal: legacy ? null : original);
        if (superseded) { trade.Supersede(); }
        await using var scope = fixture.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
        db.Add(trade);
        await db.SaveChangesAsync();
        return seed with { TradeId = trade.Id, Original = legacy ? null : original };
    }

    private TestApp App()
    {
        DateOnly day = new DateOnly(2021, 1, 1).AddDays(Interlocked.Increment(ref s_daySequence));
        var handler = new NbuTestHandler(request =>
        {
            Assert.Equal(NbuRateClient.SourceUri(day), request.RequestUri);
            return Task.FromResult(NbuRateClientTests.Response(NbuRateClientTests.Payload(day)));
        });
        var http = new HttpClient(handler);
        var factory = fixture.WithWebHostBuilder(builder => builder.ConfigureTestServices(services =>
        {
            services.RemoveAll<INbuRateClient>();
            services.AddSingleton<INbuRateClient>(new NbuRateClient(http, TimeProvider.System));
        }));
        return new(factory, http, handler, day);
    }

    private async Task<Actor> ActorAsync(TestApp app, AccountRole role = AccountRole.User)
    {
        const string password = "Rates!Testing123";
        string email = $"rates-{Guid.CreateVersion7():N}@example.test";
        Guid id;
        await using (var scope = fixture.Services.CreateAsyncScope())
        {
            var service = scope.ServiceProvider.GetRequiredService<IAccountProvisioningService>();
            var result = await service.ProvisionAsync(new(email, "Rate Tester", password, role, SupportedLanguage.English));
            Assert.True(result.Succeeded);
            id = Assert.IsType<ProvisionedAccount>(result.Account).Id;
        }
        var client = app.Factory.CreateClient(new WebApplicationFactoryClientOptions { AllowAutoRedirect = false, HandleCookies = true });
        try
        {
            var actor = new Actor(client, id, await TokenAsync(client));
            using var login = await actor.PostAsync("/api/auth/login", new { email, password });
            login.EnsureSuccessStatusCode();
            actor.Token = await TokenAsync(client);
            return actor;
        }
        catch { client.Dispose(); throw; }
    }

    private async Task<Seed> SeedAsync(Actor actor, DateOnly day, bool legacy = false, bool linked = false)
    {
        Guid portfolio = Guid.CreateVersion7();
        Guid instrument = Guid.CreateVersion7();
        Guid trade = Guid.CreateVersion7();
        Guid? rateId = linked ? Guid.CreateVersion7() : null;
        string? original = legacy ? null : string.Create(CultureInfo.InvariantCulture, $"{day:yyyy-MM-dd}T23:30:00-05:00");
        DateTimeOffset instant = original is null ? new DateTimeOffset(day.ToDateTime(new TimeOnly(23, 30)), TimeSpan.Zero)
            : DateTimeOffset.Parse(original, CultureInfo.InvariantCulture).ToUniversalTime();
        await using var scope = fixture.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
        db.AddRange(new Portfolio(portfolio, actor.Id, portfolio.ToString(), "USD", DateTimeOffset.UtcNow),
            new Instrument(instrument, instrument.ToString("N")[..20], "Test USD", InstrumentType.Stock, "USD"),
            new InvestmentTransaction(trade, portfolio, instrument, rateId, TradeSide.Buy, instant, 1.25m, 100m, 1m, executedAtOriginal: original));
        if (rateId is not null) { db.ExchangeRates.Add(new ExchangeRate(rateId.Value, "USD", day, 39.25m, "LegacyTest", DateTimeOffset.UtcNow)); }
        await db.SaveChangesAsync();
        return new(portfolio, instrument, trade, original);
    }

    private static async Task<string> TokenAsync(HttpClient client)
    {
        using var response = await client.GetAsync("/api/auth/csrf");
        using var document = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
        return Assert.IsType<string>(document.RootElement.GetProperty("token").GetString());
    }

    private static async Task<T> ReadAsync<T>(HttpResponseMessage response)
    {
        Assert.True(response.IsSuccessStatusCode, $"{response.StatusCode}: {await response.Content.ReadAsStringAsync()}");
        return Assert.IsType<T>(await response.Content.ReadFromJsonAsync<T>(JsonOptions));
    }

    private sealed record Seed(Guid PortfolioId, Guid InstrumentId, Guid TradeId, string? Original)
    {
        public string Path => $"/api/portfolios/{PortfolioId}/trades/{TradeId}/exchange-rate";
    }

    private sealed class TestApp(WebApplicationFactory<Program> factory, HttpClient http, NbuTestHandler handler, DateOnly day) : IDisposable
    {
        public WebApplicationFactory<Program> Factory { get; } = factory;
        public NbuTestHandler Handler { get; } = handler;
        public DateOnly Day { get; } = day;
        public string RatePath => string.Create(CultureInfo.InvariantCulture, $"/api/exchange-rates/usd/{Day:yyyy-MM-dd}");
        public void Dispose() { Factory.Dispose(); http.Dispose(); }
    }

    private sealed class Actor(HttpClient client, Guid id, string token) : IDisposable
    {
        public HttpClient Client { get; } = client;
        public Guid Id { get; } = id;
        public string Token { get; set; } = token;
        public async Task<HttpResponseMessage> PostAsync(string path, object? body = null, string? token = null)
        {
            using var request = new HttpRequestMessage(HttpMethod.Post, path);
            if (body is not null) { request.Content = JsonContent.Create(body, options: JsonOptions); }
            string csrf = token ?? Token;
            if (csrf.Length > 0) { request.Headers.Add("X-CSRF-TOKEN", csrf); }
            return await Client.SendAsync(request);
        }
        public void Dispose() => Client.Dispose();
    }
}