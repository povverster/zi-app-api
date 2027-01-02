using System.Net;
using System.Net.Http.Json;
using System.Text.Json;

using ZiApp.Application.Portfolios;
using ZiApp.Domain.Portfolios;

namespace ZiApp.IntegrationTests;

public sealed partial class PortfolioTests
{
    [Fact]
    public async Task BalanceRecordsAreComparedWithTheIndexAndCanBeChanged()
    {
        using var owner = await CreateActorAsync();
        var portfolio = await CreatePortfolioAsync(owner, "Balances");
        string path = $"/api/portfolios/{portfolio.Id}/balances";
        Assert.Empty((await owner.Client.GetFromJsonAsync<BalanceComparison>(path))!.Records);

        // The order of entry does not matter.
        await ChangeBalanceAsync(owner, path, new NewBalanceInput(new(2025, 2, 1), "1600", "5500"));
        var saved = await ChangeBalanceAsync(owner, path, new NewBalanceInput(new(2025, 1, 1), "1000.00", "5000"));
        Assert.Equal([new(2025, 1, 1), new(2025, 2, 1)], saved.Records.Select(item => item.Date));
        Assert.Equal(("1100", "500", null), (saved.Records[1].IndexBalanceUsd, saved.Records[1].DifferenceUsd, saved.DepositsKnownThrough));

        // A deposit added later changes the saved comparison.
        var cash = new CashStatementInput(0, "2024-12-31T00:00:00Z", "0", "2025-02-01T12:00:00Z", null,
            [new(CashMovementKind.Deposit, "550", "2025-02-01T10:00:00Z")]);
        using var statement = await owner.SendAsync(HttpMethod.Put, $"/api/portfolios/{portfolio.Id}/performance/cash", cash);
        statement.EnsureSuccessStatusCode();
        var compared = (await owner.Client.GetFromJsonAsync<BalanceComparison>(path))!;
        Assert.Equal(new BalanceRow(new(2025, 2, 1), "1600", "5500", "550", "1650", "-50"), compared.Records[1]);
        Assert.Equal(("1550", "50", "3.23", new DateOnly(2025, 2, 1)),
            (compared.Summary!.ContributedUsd, compared.Summary.GainUsd, compared.Summary.GainPercent, compared.DepositsKnownThrough));

        // A period limits only the summary.
        await ChangeBalanceAsync(owner, path, new NewBalanceInput(new(2025, 3, 1), "1680", "5500"));
        var february = (await owner.Client.GetFromJsonAsync<BalanceComparison>(path + "?from=2025-02-01&to=2025-02-28"))!;
        Assert.Equal((3, 4, new DateOnly(2025, 2, 1), new DateOnly(2025, 3, 1), "1600", "80", "1600"), (february.Records.Count, february.Periods.Count,
            february.Summary!.From, february.Summary.To, february.Summary.StartUsd, february.Summary.GainUsd, february.Summary.IndexBalanceUsd));
        Assert.Null((await owner.Client.GetFromJsonAsync<BalanceComparison>(path + "?from=2024-01-01&to=2024-12-31"))!.Summary);
        foreach (string query in new[] { "from=2025-02-01", "to=2025-02-01", "from=2025-02-02&to=2025-02-01" })
        {
            using var half = await owner.Client.GetAsync(path + "?" + query);
            await AssertBalanceProblemAsync(half, HttpStatusCode.BadRequest, "InvalidPeriod");
        }

        await ChangeBalanceAsync(owner, path + "/2025-03-01/delete", null);

        using var taken = await owner.SendAsync(HttpMethod.Post, path, new NewBalanceInput(new(2025, 2, 1), "1", "5500"));
        await AssertBalanceProblemAsync(taken, HttpStatusCode.Conflict, "DateTaken");
        var changed = await ChangeBalanceAsync(owner, path + "/2025-02-01", new BalanceInput("1700.5", "5600"), HttpMethod.Put);
        Assert.Equal(("1700.5", "5600"), (changed.Records[1].BalanceUsd, changed.Records[1].IndexLevel));
        using var unknown = await owner.SendAsync(HttpMethod.Put, path + "/2025-02-02", new BalanceInput("1", "5600"));
        Assert.Equal(HttpStatusCode.NotFound, unknown.StatusCode);

        var left = await ChangeBalanceAsync(owner, path + "/2025-01-01/delete", null);
        Assert.Equal(("1700.5", "0"), (Assert.Single(left.Records).IndexBalanceUsd, left.Records[0].DepositsUsd));
        Assert.Null(left.Summary);
        using var again = await owner.SendAsync(HttpMethod.Post, path + "/2025-01-01/delete");
        Assert.Equal(HttpStatusCode.NotFound, again.StatusCode);
    }

    [Fact]
    public async Task OnlyOneOfTwoRecordsForTheSameDayIsAdded()
    {
        using var owner = await CreateActorAsync();
        var portfolio = await CreatePortfolioAsync(owner, "Same day");
        string path = $"/api/portfolios/{portfolio.Id}/balances";
        var writes = await Task.WhenAll(
            owner.SendAsync(HttpMethod.Post, path, new NewBalanceInput(new(2025, 1, 1), "1", "5000")),
            owner.SendAsync(HttpMethod.Post, path, new NewBalanceInput(new(2025, 1, 1), "2", "5000")));
        using var a = writes[0];
        using var b = writes[1];
        Assert.Contains(writes, x => x.StatusCode == HttpStatusCode.Conflict);
        Assert.Contains(writes, x => x.StatusCode == HttpStatusCode.OK);
    }

    [Fact]
    public async Task BalanceRecordsBelongToTheirOwnerAndAnArchivedPortfolioIsReadOnly()
    {
        using var owner = await CreateActorAsync();
        using var other = await CreateActorAsync();
        var portfolio = await CreatePortfolioAsync(owner, "Private balances");
        string path = $"/api/portfolios/{portfolio.Id}/balances", day = path + "/2025-01-01";
        var input = new NewBalanceInput(new(2025, 1, 1), "1000", "5000");
        using var anonymous = await fixture.Client.GetAsync(path);
        Assert.Equal(HttpStatusCode.Unauthorized, anonymous.StatusCode);
        using var noToken = await owner.Client.PostAsJsonAsync(path, input);
        Assert.Equal(HttpStatusCode.BadRequest, noToken.StatusCode);
        using var wrong = await owner.SendAsync(HttpMethod.Post, path, input with { IndexLevel = "0" });
        await AssertBalanceProblemAsync(wrong, HttpStatusCode.BadRequest, "InvalidInput");
        await ChangeBalanceAsync(owner, path, input);

        using var foreignRead = await other.Client.GetAsync(path);
        using var foreignAdd = await other.SendAsync(HttpMethod.Post, path, input with { Date = new(2025, 1, 2) });
        using var foreignUpdate = await other.SendAsync(HttpMethod.Put, day, new BalanceInput("1", "5000"));
        using var foreignDelete = await other.SendAsync(HttpMethod.Post, day + "/delete");
        Assert.All([foreignRead, foreignAdd, foreignUpdate, foreignDelete], x => Assert.Equal(HttpStatusCode.NotFound, x.StatusCode));

        using var archived = await owner.SendAsync(HttpMethod.Post, $"/api/portfolios/{portfolio.Id}/archive");
        archived.EnsureSuccessStatusCode();
        using var add = await owner.SendAsync(HttpMethod.Post, path, input with { Date = new(2025, 1, 2) });
        using var update = await owner.SendAsync(HttpMethod.Put, day, new BalanceInput("1", "5000"));
        using var delete = await owner.SendAsync(HttpMethod.Post, day + "/delete");
        foreach (var response in new[] { add, update, delete })
        {
            await AssertBalanceProblemAsync(response, HttpStatusCode.Conflict, "Archived");
        }

        var kept = Assert.Single((await owner.Client.GetFromJsonAsync<BalanceComparison>(path))!.Records);
        Assert.Equal(("1000", "5000"), (kept.BalanceUsd, kept.IndexLevel));
    }

    private static async Task<BalanceComparison> ChangeBalanceAsync(Actor owner, string path, object? body, HttpMethod? method = null)
    {
        using var response = await owner.SendAsync(method ?? HttpMethod.Post, path, body);
        response.EnsureSuccessStatusCode();
        return (await response.Content.ReadFromJsonAsync<BalanceComparison>())!;
    }

    private static async Task AssertBalanceProblemAsync(HttpResponseMessage response, HttpStatusCode status, string code)
    {
        Assert.Equal(status, response.StatusCode);
        Assert.Equal(code, (await response.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("code").GetString());
    }
}