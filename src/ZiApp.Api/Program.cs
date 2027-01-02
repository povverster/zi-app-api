using System.Net;
using System.Text.Json.Serialization;

using Microsoft.AspNetCore.DataProtection;
using Microsoft.AspNetCore.Diagnostics.HealthChecks;
using Microsoft.AspNetCore.HttpOverrides;
using Microsoft.EntityFrameworkCore;
using Microsoft.OpenApi;

using ZiApp.Api.Accounts;
using ZiApp.Api.Health;
using ZiApp.Api.MarketData;
using ZiApp.Api.Security;
using ZiApp.Application.BrokerImports;
using ZiApp.Application.ExchangeRates;
using ZiApp.Application.Ledger;
using ZiApp.Application.MarketData;
using ZiApp.Application.Portfolios;
using ZiApp.Application.Reports;
using ZiApp.Application.Security;
using ZiApp.Application.Trading;
using ZiApp.Domain.Accounts;
using ZiApp.Infrastructure;
using ZiApp.Infrastructure.Persistence;

var migrateOnly = args is ["--migrate"];
var createUser = args is [CreateUserCommand.Name, ..];
var builder = WebApplication.CreateBuilder(migrateOnly || createUser ? [] : args);

if (createUser)
{
    // The command prints its own result. Query logs would bury the password prompt.
    builder.Logging.ClearProviders();
}

if (builder.Configuration["DataProtection:KeyDirectory"] is { Length: > 0 } directory)
{
    builder.Services.AddDataProtection()
        .SetApplicationName("ZiApp")
        .PersistKeysToFileSystem(new DirectoryInfo(directory));
}

builder.Services.AddInfrastructure();
builder.Services.AddHttpContextAccessor();
builder.Services.AddScoped<ICurrentAccount, CurrentAccount>();
builder.Services.AddScoped<IPortfolioService, PortfolioService>();
builder.Services.AddScoped<InstrumentService>();
builder.Services.AddScoped<AssetImportService>();
builder.Services.AddScoped<TradeImportService>();
builder.Services.AddScoped<CashImportService>();
builder.Services.AddScoped<TradeService>();
builder.Services.AddScoped<ExchangeRateService>();
builder.Services.AddScoped<TradeRateService>();
builder.Services.AddScoped<PendingTradeRateService>();
builder.Services.AddScoped<DividendRateService>();
builder.Services.AddScoped<SplitService>();
builder.Services.AddScoped<HoldingsService>();
builder.Services.AddScoped<PortfolioValueService>();
builder.Services.AddScoped<MarketPriceService>();
builder.Services.AddSingleton<MarketPriceRequests>();
// Tests use their own prices and never ask the source.
if (!builder.Environment.IsEnvironment("Testing")) { builder.Services.AddHostedService<MarketPriceWorker>(); }
builder.Services.AddScoped<PeriodTaxReportService>();
builder.Services.AddScoped<TaxSettingsService>();
builder.Services.AddControllers()
    .AddJsonOptions(options =>
    {
        options.JsonSerializerOptions.Converters.Add(new JsonStringEnumConverter());
    });
builder.Services.AddAuthorization(options =>
{
    options.AddPolicy(
        AuthorizationPolicies.SuperAdmin,
        policy => policy.RequireRole(nameof(AccountRole.SuperAdmin)));
    // Administrators manage accounts and the catalog; portfolios belong to regular users only.
    options.AddPolicy(
        AuthorizationPolicies.User,
        policy => policy.RequireRole(nameof(AccountRole.User)));
});
builder.Services.AddAntiforgery(options =>
{
    options.HeaderName = "X-CSRF-TOKEN";
    // Tokens arrive only in the header. Never read an upload just to look for one.
    options.SuppressReadingTokenFromFormBody = true;
    options.Cookie.Name = "ziapp.csrf";
    options.Cookie.HttpOnly = true;
    options.Cookie.SameSite = SameSiteMode.Strict;
    options.Cookie.SecurePolicy = builder.Environment.IsDevelopment()
        || builder.Environment.IsEnvironment("Testing")
            ? CookieSecurePolicy.SameAsRequest
            : CookieSecurePolicy.Always;
});
builder.Services.ConfigureApplicationCookie(options =>
{
    options.Cookie.Name = "ziapp.auth";
    options.Cookie.HttpOnly = true;
    options.Cookie.SameSite = SameSiteMode.Strict;
    options.Cookie.SecurePolicy = builder.Environment.IsDevelopment()
        || builder.Environment.IsEnvironment("Testing")
            ? CookieSecurePolicy.SameAsRequest
            : CookieSecurePolicy.Always;
    options.ExpireTimeSpan = TimeSpan.FromHours(8);
    options.SlidingExpiration = true;
    options.Events.OnValidatePrincipal = SessionValidation.ValidateAsync;
    options.Events.OnRedirectToLogin = static context =>
    {
        context.Response.StatusCode = StatusCodes.Status401Unauthorized;
        return Task.CompletedTask;
    };
    options.Events.OnRedirectToAccessDenied = static context =>
    {
        context.Response.StatusCode = StatusCodes.Status403Forbidden;
        return Task.CompletedTask;
    };
});
builder.Services.AddHealthChecks()
    .AddCheck<DatabaseHealthCheck>("database", tags: ["ready"]);
builder.Services.AddSwaggerGen(options =>
{
    options.SwaggerDoc("v1", new OpenApiInfo
    {
        Title = "ZiApp API",
        Version = "v1",
    });
});

var app = builder.Build();

// Explicit, one-shot deployment command. No listener or account creation.
if (migrateOnly)
{
    await using var scope = app.Services.CreateAsyncScope();
    var database = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
    await database.Database.MigrateAsync();
    return;
}

// Explicit, one-shot operator command. No listener.
if (createUser)
{
    Environment.ExitCode = await CreateUserCommand.RunAsync(
        args[1..], app.Services, CreateUserCommand.ReadPassword, Console.Out, Console.Error);
    return;
}

if (app.Environment.IsDevelopment() || app.Environment.IsEnvironment("Testing"))
{
    app.UseSwagger();
    app.UseSwaggerUI(options =>
    {
        options.SwaggerEndpoint("/swagger/v1/swagger.json", "ZiApp API v1");
        options.RoutePrefix = "swagger";
    });
}

if (app.Configuration["ReverseProxy:Address"] is { Length: > 0 } proxyAddress)
{
    var options = new ForwardedHeadersOptions
    {
        ForwardedHeaders = ForwardedHeaders.XForwardedProto,
        ForwardLimit = 1,
    };
    options.KnownIPNetworks.Clear();
    options.KnownProxies.Clear();
    options.KnownProxies.Add(IPAddress.Parse(proxyAddress));
    app.UseForwardedHeaders(options);
}

app.UseAuthentication();
app.UseAuthorization();

app.MapHealthChecks("/health/live", new HealthCheckOptions
{
    Predicate = _ => false,
});
app.MapHealthChecks("/health", new HealthCheckOptions
{
    Predicate = registration => registration.Tags.Contains("ready"),
});
app.MapControllers();

app.Run();

public partial class Program;
