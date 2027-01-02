using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;

using ZiApp.Application.Accounts;
using ZiApp.Application.BrokerImports;
using ZiApp.Application.ExchangeRates;
using ZiApp.Application.Ledger;
using ZiApp.Application.MarketData;
using ZiApp.Application.Portfolios;
using ZiApp.Application.Reports;
using ZiApp.Application.Trading;
using ZiApp.Infrastructure.ExchangeRates;
using ZiApp.Infrastructure.Identity;
using ZiApp.Infrastructure.MarketData;
using ZiApp.Infrastructure.Persistence;

namespace ZiApp.Infrastructure;

public static class DependencyInjection
{
    public static IServiceCollection AddInfrastructure(this IServiceCollection services)
    {
        services.AddDbContext<ApplicationDbContext>((serviceProvider, options) =>
        {
            var configuration = serviceProvider.GetRequiredService<IConfiguration>();
            var connectionString = configuration.GetConnectionString("Database");

            if (string.IsNullOrWhiteSpace(connectionString))
            {
                throw new InvalidOperationException(
                    "The ConnectionStrings:Database configuration value is required.");
            }

            options.UseNpgsql(connectionString);
        });

        services.AddIdentity<ApplicationUser, IdentityRole<Guid>>(options =>
        {
            options.Password.RequiredLength = 12;
            options.Password.RequiredUniqueChars = 1;
            options.Password.RequireDigit = true;
            options.Password.RequireLowercase = true;
            options.Password.RequireNonAlphanumeric = true;
            options.Password.RequireUppercase = true;

            options.Lockout.AllowedForNewUsers = true;
            options.Lockout.DefaultLockoutTimeSpan = TimeSpan.FromMinutes(15);
            options.Lockout.MaxFailedAccessAttempts = 5;

            options.SignIn.RequireConfirmedAccount = false;
            options.User.RequireUniqueEmail = true;
        })
            .AddEntityFrameworkStores<ApplicationDbContext>()
            .AddDefaultTokenProviders();

        services.AddScoped<IAccountProvisioningService, AccountProvisioningService>();
        services.AddScoped<IAccountManagementService, AccountManagementService>();
        services.AddScoped<IPortfolioRepository, PortfolioRepository>();
        services.AddScoped<IPortfolioCashRepository, PortfolioCashRepository>();
        services.AddScoped<IPortfolioBalanceRepository, PortfolioBalanceRepository>();
        services.AddScoped<ITradingRepository, TradingRepository>();
        services.AddScoped<IBrokerImportRepository, BrokerImportRepository>();
        services.AddScoped<ISplitRepository, SplitRepository>();
        services.AddScoped<IHoldingsRepository, HoldingsRepository>();
        services.AddScoped<IPortfolioValueRepository, PortfolioValueRepository>();
        services.AddScoped<IPeriodTaxRepository, PeriodTaxRepository>();
        services.AddScoped<ITaxSettingsRepository, TaxSettingsRepository>();
        services.AddScoped<IMarketCloseStore, MarketCloseStore>();
        services.AddSingleton(TimeProvider.System);
        services.AddScoped<IExchangeRateRepository, ExchangeRateRepository>();
        services.AddScoped<ITradeRateRepository, TradeRateRepository>();
        services.AddScoped<IPendingTradeRateRepository, PendingTradeRateRepository>();
        services.AddHttpClient<INbuRateClient, NbuRateClient>(client => client.Timeout = Timeout.InfiniteTimeSpan)
            .ConfigurePrimaryHttpMessageHandler(() => new HttpClientHandler { AllowAutoRedirect = false });
        services.AddHttpClient<IMarketPriceClient, Freedom24PriceClient>(client =>
        {
            client.Timeout = Timeout.InfiniteTimeSpan;
            // Says honestly that this is a program. Never use the name of a browser here.
            client.DefaultRequestHeaders.UserAgent.ParseAdd("portfolio-prices/1.0");
        })
            .ConfigurePrimaryHttpMessageHandler(() => new HttpClientHandler { AllowAutoRedirect = false });

        return services;
    }
}
