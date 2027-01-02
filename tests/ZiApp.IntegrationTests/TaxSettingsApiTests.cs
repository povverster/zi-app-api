using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using System.Text.Json.Serialization;

using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

using ZiApp.Application.Accounts;
using ZiApp.Application.Reports;
using ZiApp.Application.Trading;
using ZiApp.Domain.Accounts;
using ZiApp.Infrastructure.Persistence;

namespace ZiApp.IntegrationTests;

public sealed class TaxSettingsApiTests(ApiFixture fixture) : IClassFixture<ApiFixture>
{
    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web)
    {
        Converters = { new JsonStringEnumConverter() }
    };

    [Fact]
    public async Task EveryYearKeepsItsOwnRatesAndTheirHistory()
    {
        using var actor = await ActorAsync();
        var first = await SettingsAsync(actor, 2024, "10", "1.5");
        var other = await SettingsAsync(actor, 2025);
        var replacement = await SettingsAsync(actor, 2024, "20", "7");
        Assert.Equal((2024, "20", "7", "9"), (replacement.TaxYear, replacement.InvestmentIncomePercent,
            replacement.MilitaryPercent, replacement.DividendIncomePercent));

        using var latest = await actor.Client.GetAsync("/api/tax-settings/2024");
        Assert.Equal(replacement, await ReadAsync<TaxSettingsDetails>(latest));
        using var history = await actor.Client.GetAsync("/api/tax-settings/2024/history");
        var saved = await ReadAsync<TradingPage<TaxSettingsDetails>>(history);
        Assert.Equal((2, 2), (saved.TotalCount, saved.Items.Count));
        Assert.Equal([replacement, first], saved.Items);
        using var otherYear = await actor.Client.GetAsync("/api/tax-settings/2025");
        Assert.Equal(other, await ReadAsync<TaxSettingsDetails>(otherYear));
    }

    [Fact]
    public async Task AdministratorsCannotUseTaxSettings()
    {
        using var admin = await ActorAsync(AccountRole.SuperAdmin);
        foreach (string path in new[] { "/api/tax-settings/2025", "/api/tax-settings/2025/history" })
        {
            using var response = await admin.Client.GetAsync(path);
            Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode);
        }
        using var settings = await admin.PostAsync("/api/tax-settings/2025", new SaveTaxSettingsInput("18", "5", "9"));
        Assert.Equal(HttpStatusCode.Forbidden, settings.StatusCode);
    }

    [Fact]
    public async Task AccountsSeeOnlyTheirOwnSettings()
    {
        using var owner = await ActorAsync();
        using var stranger = await ActorAsync();
        await SettingsAsync(owner);
        using var none = await stranger.Client.GetAsync("/api/tax-settings/2025");
        Assert.Equal(HttpStatusCode.NotFound, none.StatusCode);
        var own = await SettingsAsync(stranger, 2025, "20", "7");
        using var settings = await stranger.Client.GetAsync("/api/tax-settings/2025");
        Assert.Equal(own, await ReadAsync<TaxSettingsDetails>(settings));
        using var history = await stranger.Client.GetAsync("/api/tax-settings/2025/history");
        Assert.Equal([own], (await ReadAsync<TradingPage<TaxSettingsDetails>>(history)).Items);
    }

    [Fact]
    public async Task AnonymousCsrfAndInactiveAccountsAreRejected()
    {
        using var anonymous = await fixture.Client.GetAsync("/api/tax-settings/2025");
        Assert.Equal(HttpStatusCode.Unauthorized, anonymous.StatusCode);
        using var actor = await ActorAsync();
        await SettingsAsync(actor);
        using var missingCsrf = await actor.PostAsync("/api/tax-settings/2025", new SaveTaxSettingsInput("18", "5", "9"), "");
        Assert.Equal(HttpStatusCode.BadRequest, missingCsrf.StatusCode);
        await using (var scope = fixture.Services.CreateAsyncScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
            (await db.UserAccounts.SingleAsync(a => a.Id == actor.Id)).Deactivate();
            await db.SaveChangesAsync();
        }
        foreach (string path in new[] { "/api/tax-settings/2025", "/api/tax-settings/2025/history", "/api/tax-report?from=2025-01-01&to=2025-12-31" })
        {
            using var response = await actor.Client.GetAsync(path);
            Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
        }
        using var inactive = await actor.PostAsync("/api/tax-settings/2025", new SaveTaxSettingsInput("18", "5", "9"));
        Assert.Equal(HttpStatusCode.Unauthorized, inactive.StatusCode);
    }

    [Theory]
    [InlineData("18.00001")]
    [InlineData("-1")]
    [InlineData("101")]
    [InlineData("18,5")]
    [InlineData(null)]
    public async Task InvalidSettingsDoNotSave(string? rate)
    {
        using var actor = await ActorAsync();
        using var response = await actor.PostAsync("/api/tax-settings/2025", new SaveTaxSettingsInput(rate!, "5", "9"));
        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        using var latest = await actor.Client.GetAsync("/api/tax-settings/2025");
        Assert.Equal(HttpStatusCode.NotFound, latest.StatusCode);
    }

    [Theory]
    [InlineData("/api/tax-settings/1999")]
    [InlineData("/api/tax-settings/9999")]
    [InlineData("/api/tax-settings/2025/history?page=0")]
    [InlineData("/api/tax-settings/2025/history?pageSize=101")]
    public async Task InvalidYearOrPaginationIsRejected(string path)
    {
        using var actor = await ActorAsync();
        using var response = await actor.Client.GetAsync(path);
        await ErrorAsync(response, 400, "InvalidInput");
    }

    private static async Task<TaxSettingsDetails> SettingsAsync(Actor actor, int year = 2025, string income = "18", string military = "5")
    {
        using var response = await actor.PostAsync($"/api/tax-settings/{year}", new SaveTaxSettingsInput(income, military, "9"));
        return await ReadAsync<TaxSettingsDetails>(response, HttpStatusCode.Created);
    }

    private async Task<Actor> ActorAsync(AccountRole role = AccountRole.User)
    {
        const string password = "Settings!Testing123";
        string email = $"tax-settings-{Guid.CreateVersion7():N}@example.test";
        Guid id;
        await using (var scope = fixture.Services.CreateAsyncScope())
        {
            var provision = await scope.ServiceProvider.GetRequiredService<IAccountProvisioningService>()
                .ProvisionAsync(new(email, "Tax tester", password, role, SupportedLanguage.English));
            Assert.True(provision.Succeeded);
            id = Assert.IsType<ProvisionedAccount>(provision.Account).Id;
        }
        var client = fixture.CreateClient(new WebApplicationFactoryClientOptions { HandleCookies = true, AllowAutoRedirect = false });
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

    private static async Task<string> TokenAsync(HttpClient client)
    {
        using var response = await client.GetAsync("/api/auth/csrf");
        using var json = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
        return json.RootElement.GetProperty("token").GetString()!;
    }

    private static async Task<T> ReadAsync<T>(HttpResponseMessage response, HttpStatusCode status = HttpStatusCode.OK)
    {
        Assert.True(response.StatusCode == status, await response.Content.ReadAsStringAsync());
        return Assert.IsType<T>(await response.Content.ReadFromJsonAsync<T>(JsonOptions));
    }

    private static async Task ErrorAsync(HttpResponseMessage response, int status, string code)
    {
        Assert.Equal((HttpStatusCode)status, response.StatusCode);
        using var json = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
        Assert.Equal(code, json.RootElement.GetProperty("code").GetString());
    }

    private sealed class Actor(HttpClient client, Guid id, string token) : IDisposable
    {
        public HttpClient Client { get; } = client;
        public Guid Id { get; } = id;
        public string Token { get; set; } = token;
        public async Task<HttpResponseMessage> PostAsync(string path, object input, string? csrf = null)
        {
            using var request = new HttpRequestMessage(HttpMethod.Post, path) { Content = JsonContent.Create(input) };
            string selected = csrf ?? Token;
            if (selected.Length > 0) { request.Headers.Add("X-CSRF-TOKEN", selected); }
            return await Client.SendAsync(request);
        }
        public void Dispose() => Client.Dispose();
    }
}
