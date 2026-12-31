using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using System.Text.Json.Serialization;

using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

using ZiApp.Application.Accounts;
using ZiApp.Application.BrokerImports;
using ZiApp.Application.Trading;
using ZiApp.Domain.Accounts;
using ZiApp.Domain.Instruments;
using ZiApp.Infrastructure.Persistence;
using ZiApp.UnitTests.BrokerImports;

namespace ZiApp.IntegrationTests;

public sealed class InstrumentImportTests(ApiFixture fixture) : IClassFixture<ApiFixture>
{
    private const string AddPath = "/api/instruments/import";
    private const string PreviewPath = AddPath + "/preview";

    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web)
    {
        Converters = { new JsonStringEnumConverter() },
    };

    [Fact]
    public async Task PreviewSeparatesMissingExistingAndUnsupportedAssetsWithoutSavingAnything()
    {
        using Client admin = await SignInAsync(AccountRole.SuperAdmin);
        string known = Symbol(), missing = Symbol(), named = Symbol();
        using var added = await admin.AddAsync(new InstrumentInput(known, "TEST", "Known asset", InstrumentType.Stock));
        Assert.Equal(HttpStatusCode.OK, added.StatusCode);
        int before = await CountAsync();

        using var response = await admin.PreviewAsync(
            ("Trades.xlsx", TestWorkbook.Trades(known + ".US", missing + ".US", named + ".US", "EUR/USD", "FAKE.EU")),
            ("cash_flow.xlsx", TestWorkbook.CashFlow($"Dividends on security (Invented Fund ETF ({named}.US)), record date 2025-01-02.")));
        var preview = await ReadAsync<AssetImportPreview>(response);

        Assert.Equal(new BrokerAsset[] { new(missing, null), new(named, "Invented Fund ETF") }.OrderBy(item => item.Symbol, StringComparer.Ordinal),
            preview.Missing);
        Assert.Equal(known, Assert.Single(preview.Existing).Symbol);
        Assert.Equal(["FAKE.EU"], preview.UnsupportedTickers);
        Assert.True(response.Headers.CacheControl?.NoStore);
        Assert.Equal(before, await CountAsync());
    }

    [Fact]
    public async Task CompletedAssetsAreAddedAndNoLongerMissing()
    {
        using Client admin = await SignInAsync(AccountRole.SuperAdmin);
        string first = Symbol(), second = Symbol();
        using var response = await admin.AddAsync(
            new InstrumentInput(first, " arca ", " First Fund ", InstrumentType.Etf),
            new InstrumentInput(second, "NYSE", "Second Company", InstrumentType.Stock, TestIsin.Create()));
        var result = await ReadAsync<AssetImportResult>(response);

        Assert.Equal([first, second], result.Added.Select(item => item.Symbol));
        Assert.Equal(("ARCA", "First Fund", "USD"), (result.Added[0].ExchangeCode, result.Added[0].Name, result.Added[0].CurrencyCode));
        using var get = await admin.Http.GetAsync($"/api/instruments/{result.Added[0].Id}");
        Assert.Equal(result.Added[0], await ReadAsync<InstrumentDetails>(get));

        using var again = await admin.PreviewAsync(("Trades.xlsx", TestWorkbook.Trades(first + ".US", second + ".US")));
        var preview = await ReadAsync<AssetImportPreview>(again);
        Assert.Empty(preview.Missing);
        Assert.Equal(2, preview.Existing.Count);
    }

    [Fact]
    public async Task OneRejectedAssetLeavesTheCatalogUnchanged()
    {
        using Client admin = await SignInAsync(AccountRole.SuperAdmin);
        string isin = TestIsin.Create();
        var valid = new InstrumentInput(Symbol(), "TEST", "Valid", InstrumentType.Stock, isin);
        using var saved = await admin.AddAsync(valid);
        Assert.Equal(HttpStatusCode.OK, saved.StatusCode);
        int before = await CountAsync();
        var other = valid with { Symbol = Symbol(), Isin = null };

        // The broker names no exchange, so the same symbol on another exchange is a duplicate too.
        await AssertProblemAsync(await admin.AddAsync(other, valid with { Isin = null, ExchangeCode = "NYSE" }),
            HttpStatusCode.Conflict, "Duplicate", valid.Symbol);
        string sameIsin = Symbol();
        await AssertProblemAsync(await admin.AddAsync(other, valid with { Symbol = sameIsin }), HttpStatusCode.Conflict, "Duplicate", sameIsin);
        await AssertProblemAsync(await admin.AddAsync(other, other with { Symbol = other.Symbol.ToLowerInvariant(), ExchangeCode = "NYSE" }),
            HttpStatusCode.Conflict, "Duplicate", other.Symbol);
        await AssertProblemAsync(await admin.AddAsync(other, valid with { Symbol = "BAD", ExchangeCode = " " }),
            HttpStatusCode.BadRequest, "InvalidInput", "BAD");
        await AssertProblemAsync(await admin.AddAsync(), HttpStatusCode.BadRequest, "InvalidInput", null);
        Assert.Equal(before, await CountAsync());
    }

    [Fact]
    public async Task UnsupportedFilesAreNamedAndEmptyUploadsAreRefused()
    {
        using Client admin = await SignInAsync(AccountRole.SuperAdmin);
        byte[] trades = TestWorkbook.Trades("DEMO.US");
        await AssertProblemAsync(await admin.PreviewAsync(("Trades.xlsx", trades), ("balance.xlsx", TestWorkbook.Create(["Date", "Balance"]))),
            HttpStatusCode.BadRequest, "UnsupportedFile", "balance.xlsx");
        await AssertProblemAsync(await admin.PreviewAsync(("noise.xlsx", new byte[1024 * 1024])),
            HttpStatusCode.BadRequest, "UnsupportedFile", "noise.xlsx");
        await AssertProblemAsync(await admin.PreviewAsync(("notes.xlsx", [1, 2, 3])), HttpStatusCode.BadRequest, "UnsupportedFile", "notes.xlsx");
        await AssertProblemAsync(await admin.PreviewAsync([.. Enumerable.Range(0, 11).Select(index => ($"{index}.xlsx", trades))]),
            HttpStatusCode.BadRequest, "InvalidInput", null);

        using var none = await admin.PreviewAsync();
        Assert.Equal(HttpStatusCode.BadRequest, none.StatusCode);
        using var large = await admin.PreviewAsync(("large.xlsx", new byte[(2 * 1024 * 1024) + 1]));
        Assert.Contains(large.StatusCode, new[] { HttpStatusCode.BadRequest, HttpStatusCode.RequestEntityTooLarge });
    }

    [Fact]
    public async Task OnlySignedInAdministratorsWithACsrfTokenCanImport()
    {
        var file = ("Trades.xlsx", new byte[1024 * 1024]);
        var input = new InstrumentInput(Symbol(), "TEST", "Not saved", InstrumentType.Stock);
        int before = await CountAsync();
        using Client user = await SignInAsync(AccountRole.User);
        using Client admin = await SignInAsync(AccountRole.SuperAdmin);
        using var anonymous = new Client(fixture.CreateClient());
        foreach (var (client, token, expected) in new[]
        {
            (anonymous, "", HttpStatusCode.Unauthorized),
            (user, user.Token, HttpStatusCode.Forbidden),
            (admin, "", HttpStatusCode.BadRequest),
            (admin, "invalid", HttpStatusCode.BadRequest),
        })
        {
            client.Token = token;
            using var preview = await client.PreviewAsync(file);
            using var add = await client.AddAsync(input);
            Assert.Equal((expected, expected), (preview.StatusCode, add.StatusCode));
        }

        Assert.Equal(before, await CountAsync());
    }

    private static string Symbol() => "I" + Guid.CreateVersion7().ToString("N")[^20..].ToUpperInvariant();

    private async Task<int> CountAsync()
    {
        await using var scope = fixture.Services.CreateAsyncScope();
        return await scope.ServiceProvider.GetRequiredService<ApplicationDbContext>().Instruments.CountAsync();
    }

    private static async Task<T> ReadAsync<T>(HttpResponseMessage response)
    {
        Assert.True(response.StatusCode == HttpStatusCode.OK, $"{response.StatusCode}: {await response.Content.ReadAsStringAsync()}");
        return Assert.IsType<T>(await response.Content.ReadFromJsonAsync<T>(JsonOptions));
    }

    private static async Task AssertProblemAsync(HttpResponseMessage response, HttpStatusCode status, string code, string? subject)
    {
        using (response)
        {
            using var problem = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
            Assert.Equal((status, code, subject), (response.StatusCode, problem.RootElement.GetProperty("code").GetString(),
                problem.RootElement.GetProperty("subject").GetString()));
        }
    }

    private async Task<Client> SignInAsync(AccountRole role)
    {
        const string password = "Importing!Testing123";
        string email = $"import-{Guid.CreateVersion7():N}@example.test";
        await using (var scope = fixture.Services.CreateAsyncScope())
        {
            var result = await scope.ServiceProvider.GetRequiredService<IAccountProvisioningService>()
                .ProvisionAsync(new ProvisionAccountCommand(email, "Importer", password, role, SupportedLanguage.English));
            Assert.True(result.Succeeded, string.Join(" ", result.Errors));
        }

        var client = new Client(fixture.CreateClient(new WebApplicationFactoryClientOptions { AllowAutoRedirect = false, HandleCookies = true }));
        await client.RefreshTokenAsync();
        using var login = await client.PostAsync("/api/auth/login", JsonContent.Create(new { email, password }));
        login.EnsureSuccessStatusCode();
        await client.RefreshTokenAsync();
        return client;
    }

    private sealed class Client(HttpClient http) : IDisposable
    {
        public HttpClient Http { get; } = http;
        public string Token { get; set; } = "";

        public Task<HttpResponseMessage> AddAsync(params InstrumentInput[] instruments) =>
            PostAsync(AddPath, JsonContent.Create(new AssetImportInput(instruments), options: JsonOptions));

        public Task<HttpResponseMessage> PreviewAsync(params (string Name, byte[] Content)[] files)
        {
            var form = new MultipartFormDataContent();
            foreach (var (name, content) in files) { form.Add(new ByteArrayContent(content), "files", name); }
            return PostAsync(PreviewPath, form);
        }

        public async Task<HttpResponseMessage> PostAsync(string path, HttpContent content)
        {
            using var request = new HttpRequestMessage(HttpMethod.Post, path) { Content = content };
            if (Token.Length > 0) { request.Headers.Add("X-CSRF-TOKEN", Token); }
            return await Http.SendAsync(request);
        }

        public async Task RefreshTokenAsync()
        {
            using var document = JsonDocument.Parse(await Http.GetStringAsync("/api/auth/csrf"));
            Token = Assert.IsType<string>(document.RootElement.GetProperty("token").GetString());
        }

        public void Dispose() => Http.Dispose();
    }
}
