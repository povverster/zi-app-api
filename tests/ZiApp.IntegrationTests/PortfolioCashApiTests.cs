using System.Net;
using System.Net.Http.Json;
using System.Text.Json;

using ZiApp.Application.Portfolios;
using ZiApp.Domain.Portfolios;

namespace ZiApp.IntegrationTests;

public sealed partial class PortfolioTests
{
    private const string Opening = "2025-02-03T16:00:00-05:00";
    private const string Through = "2025-02-06T16:00:00-05:00";

    [Fact]
    public async Task CashStatementPreservesFixtureInputsAndRevisions()
    {
        using var owner = await CreateActorAsync();
        var portfolio = await CreatePortfolioAsync(owner, "Performance fixture");
        string path = $"/api/portfolios/{portfolio.Id}/performance/cash";
        var empty = await owner.Client.GetFromJsonAsync<JsonElement>(path);
        Assert.Equal(0, empty.GetProperty("revision").GetInt32());
        Assert.Equal(JsonValueKind.Null, empty.GetProperty("openingUsd").ValueKind);

        CashMovementInput[] movements = [
            new(CashMovementKind.Deposit, "100", "2025-02-04T09:30:00-05:00"),
            new(CashMovementKind.NetDividend, "12.10", Through),
            new(CashMovementKind.Withdrawal, "100", Through),
        ];
        var input = new CashStatementInput(0, Opening, "200", Through, null, movements);
        using var saved = await owner.SendAsync(HttpMethod.Put, path, input);
        var first = await ReadAsync<JsonElement>(saved);
        Assert.Equal(1, first.GetProperty("revision").GetInt32());
        Assert.Equal("200", first.GetProperty("openingUsd").GetString());
        var entries = first.GetProperty("movements");
        Assert.Equal(3, entries.GetArrayLength());
        Assert.Equal("Deposit", entries[0].GetProperty("kind").GetString());
        Assert.Equal("NetDividend", entries[1].GetProperty("kind").GetString());
        Assert.Equal("12.1", entries[1].GetProperty("amountUsd").GetString());
        Assert.Equal(Through, entries[1].GetProperty("effectiveAtOriginal").GetString());
        Assert.Equal(21, entries[1].GetProperty("effectiveAtUtc").GetDateTimeOffset().Hour);
        Assert.Equal("Withdrawal", entries[2].GetProperty("kind").GetString());
        Assert.Equal(JsonValueKind.Null, first.GetProperty("dividendsConfirmedThroughUtc").ValueKind);
        Assert.Equal(21, first.GetProperty("flowsConfirmedThroughUtc").GetDateTimeOffset().Hour);

        using var replay = await owner.SendAsync(HttpMethod.Put, path, input);
        Assert.Equal(1, (await ReadAsync<JsonElement>(replay)).GetProperty("revision").GetInt32());
        var replacement = input with { ExpectedRevision = 1, OpeningUsd = "0", DividendsConfirmedThrough = Through, Movements = [] };
        using var replaced = await owner.SendAsync(HttpMethod.Put, path, replacement);
        var second = await ReadAsync<JsonElement>(replaced);
        Assert.Equal("0", second.GetProperty("openingUsd").GetString());
        Assert.Equal(0, second.GetProperty("movements").GetArrayLength());
        Assert.Equal(2, second.GetProperty("revision").GetInt32());
        Assert.Equal(21, second.GetProperty("dividendsConfirmedThroughUtc").GetDateTimeOffset().Hour);
        var history = await owner.Client.GetFromJsonAsync<JsonElement>(path + "?revision=1");
        Assert.Equal(3, history.GetProperty("movements").GetArrayLength());

        using var stale = await owner.SendAsync(HttpMethod.Put, path, input);
        Assert.Equal(HttpStatusCode.Conflict, stale.StatusCode);
        var writes = await Task.WhenAll(
            owner.SendAsync(HttpMethod.Put, path, replacement with { ExpectedRevision = 2, OpeningUsd = "5" }),
            owner.SendAsync(HttpMethod.Put, path, replacement with { ExpectedRevision = 2, OpeningUsd = "6" }));
        using var a = writes[0];
        using var b = writes[1];
        Assert.Contains(writes, x => x.StatusCode == HttpStatusCode.Conflict);
        Assert.Contains(writes, x => x.StatusCode == HttpStatusCode.OK);
    }

    [Fact]
    public async Task CashStatementRequiresOwnerAndCsrfAndProtectsArchive()
    {
        using var owner = await CreateActorAsync();
        using var other = await CreateActorAsync();
        var portfolio = await CreatePortfolioAsync(owner, "Private statement");
        string path = $"/api/portfolios/{portfolio.Id}/performance/cash";
        var input = new CashStatementInput(0, Opening, "0", null, null, []);
        using var anon = await fixture.Client.GetAsync(path);
        Assert.Equal(HttpStatusCode.Unauthorized, anon.StatusCode);
        using var noToken = await owner.Client.PutAsJsonAsync(path, input);
        Assert.Equal(HttpStatusCode.BadRequest, noToken.StatusCode);
        using var foreignGet = await other.Client.GetAsync(path);
        using var foreignPut = await other.SendAsync(HttpMethod.Put, path, input);
        Assert.Equal(HttpStatusCode.NotFound, foreignGet.StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, foreignPut.StatusCode);

        using var badInstrument = await owner.SendAsync(HttpMethod.Put, path, input with
        {
            Movements = [new(CashMovementKind.NetDividend, "1", Through, Guid.CreateVersion7())],
        });
        Assert.Equal(HttpStatusCode.BadRequest, badInstrument.StatusCode);
        using var valid = await owner.SendAsync(HttpMethod.Put, path, input);
        valid.EnsureSuccessStatusCode();
        using var archived = await owner.SendAsync(HttpMethod.Post, $"/api/portfolios/{portfolio.Id}/archive");
        archived.EnsureSuccessStatusCode();
        using var read = await owner.Client.GetAsync(path);
        read.EnsureSuccessStatusCode();
        using var blocked = await owner.SendAsync(HttpMethod.Put, path, input with { ExpectedRevision = 1 });
        Assert.Equal(HttpStatusCode.Conflict, blocked.StatusCode);
    }
}
