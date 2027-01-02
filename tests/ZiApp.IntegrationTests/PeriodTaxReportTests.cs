using System.Data.Common;
using System.Globalization;
using System.Net;
using System.Net.Http.Json;
using System.Security.Cryptography;

using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.Extensions.DependencyInjection;

using ZiApp.Application.ExchangeRates;
using ZiApp.Application.Portfolios;
using ZiApp.Application.Reports;
using ZiApp.Domain.ExchangeRates;
using ZiApp.Domain.Instruments;
using ZiApp.Domain.Portfolios;
using ZiApp.Domain.Transactions;
using ZiApp.Infrastructure.Persistence;

namespace ZiApp.IntegrationTests;

// Invented trades. Every expected amount was worked out by hand, see the comments.
public sealed partial class PortfolioTests
{
    private const string Year2019 = "from=2019-01-01&to=2019-12-31";

    [Fact]
    public async Task TaxReportCoversSalesAndDividendsOfTheChosenDates()
    {
        using var owner = await CreateActorAsync();
        var portfolio = await CreatePortfolioAsync(owner, "Main");
        string asset = await SeedMainAsync(owner, portfolio.Id);

        var noTaxRates = await TaxReportAsync(owner, $"{Year2019}&portfolioId={portfolio.Id}");
        Assert.Equal((null, 0), (noTaxRates.Report, noTaxRates.MissingRates.Count));
        Assert.Equal([2019], noTaxRates.YearsWithoutTaxRates);
        await SaveTaxRatesAsync(owner, 2019, "20", "1", "1");
        await SaveTaxRatesAsync(owner, 2019, "18", "5", "9"); // Only the newest rates count.

        var report = (await TaxReportAsync(owner, $"{Year2019}&portfolioId={portfolio.Id}")).Report!;
        var main = Assert.Single(report.Portfolios);
        // 10 units at 100 USD from the first purchase, then 5 of the 10 units at 120 USD from the second one.
        Assert.Equal(
        [
            // 1300 × 26 − 1000 × 27 − 2 × 27 − 3 × 26 = 6668
            new PeriodSales("1000", "27000", "1300", "33800", "5", "132", "295", "6668"),
            // 650 × 26 − 600 × 28 − 1.5 × 28 − 1.5 × 26 = 19
            new PeriodSales("600", "16800", "650", "16900", "3", "81", "47", "19"),
        ], main.SaleRows.Select(row => row.Amounts));
        Assert.Equal([(asset, "10", new DateOnly(2018, 12, 20), "27"), (asset, "5", new DateOnly(2019, 2, 1), "28")],
            main.SaleRows.Select(row => (row.Symbol, row.Quantity, row.BoughtOn, row.PurchaseRate)));
        Assert.All(main.SaleRows, row => Assert.Equal((new DateOnly(2019, 3, 1), "26"), (row.SoldOn, row.SaleRate)));
        Assert.Equal(new PeriodSales("1600", "43800", "1950", "50700", "8", "213", "342", "6687"), report.Sales);
        // The cost has both fees: 43800 + 213.
        var byAsset = Assert.Single(report.AssetSales);
        Assert.Equal((2019, new PeriodAssetAmounts("50700.00", "44013.00", "6687.00")), (byAsset.Year, byAsset.Total));
        Assert.Equal([new(asset, "Invented asset", byAsset.Total)], byAsset.Assets);
        // The tax withheld abroad is part of the income: (8.5 + 1.5) × 26.5 and (4.25 + 0.75) × 24.
        Assert.Equal(
        [
            new(new(2019, 4, 10), asset, "Invented asset", "10", "26.5", "265", "1.5"),
            new(new(2019, 12, 31), asset, "Invented asset", "5", "24", "120", "0.75"),
        ], main.DividendRows);
        Assert.Equal(new PeriodDividends("15", "385", "2.25"), report.Dividends);
        var dividendsByAsset = Assert.Single(report.AssetDividends);
        Assert.Equal((2019, report.Dividends), (dividendsByAsset.Year, dividendsByAsset.Total));
        Assert.Equal([new(asset, "Invented asset", report.Dividends)], dividendsByAsset.Assets);
        Assert.Equal(new PeriodTaxYear(2019, "18", "9", "5", new("6687", "6687", "1203.66", "334.35", "1538.01"), "0", "0",
            new("385", "385", "34.65", "19.25", "53.90"), "1591.91"), Assert.Single(report.Years));
        Assert.Equal("1591.91", report.TotalTaxUah);
        Assert.Equal((null, new DateOnly(2020, 6, 1)), (main.DividendsFrom, main.DividendsThrough));

        // The quarters contain the same sales and dividends, each of them once.
        string[] quarters = ["from=2019-01-01&to=2019-03-31", "from=2019-04-01&to=2019-06-30", "from=2019-07-01&to=2019-09-30", "from=2019-10-01&to=2019-12-31"];
        var parts = new List<PeriodTaxReport>();
        foreach (string quarter in quarters) { parts.Add((await TaxReportAsync(owner, $"{quarter}&portfolioId={portfolio.Id}")).Report!); }
        Assert.Equal(["1538.01", "37.10", "0.00", "16.80"], parts.Select(part => part.TotalTaxUah));
        Assert.Equal(["6687", "0", "0", "0"], parts.Select(part => part.Sales.ProfitUah));
        Assert.Empty(parts[2].Years);
        Assert.Equal([1, 0, 0, 0], parts.Select(part => part.AssetSales.Count));
        Assert.Equal([0, 1, 0, 1], parts.Select(part => part.AssetDividends.Count));

        // The first and the last day belong to the period.
        var oneDay = (await TaxReportAsync(owner, $"from=2019-03-01&to=2019-03-01&portfolioId={portfolio.Id}")).Report!;
        Assert.Equal(report.Sales, oneDay.Sales);
        var dayAfter = (await TaxReportAsync(owner, $"from=2019-03-02&to=2019-04-09&portfolioId={portfolio.Id}")).Report!;
        Assert.Equal(("0", "0"), (dayAfter.Sales.ProfitUah, dayAfter.Dividends.BeforeTaxUah));
    }

    [Fact]
    public async Task TaxReportTaxesEachYearWithItsOwnRates()
    {
        using var owner = await CreateActorAsync();
        var portfolio = await CreatePortfolioAsync(owner, "Two years");
        await SeedMainAsync(owner, portfolio.Id);
        await SaveTaxRatesAsync(owner, 2019, "18", "5", "9");
        string dates = $"from=2019-12-01&to=2020-01-31&portfolioId={portfolio.Id}";
        Assert.Equal([2020], (await TaxReportAsync(owner, dates)).YearsWithoutTaxRates);
        await SaveTaxRatesAsync(owner, 2020, "18", "1.5", "9");

        var report = (await TaxReportAsync(owner, dates)).Report!;
        // The sale was on January 1 for the broker, but still on December 31 in UTC.
        // 700 × 23.5 − 600 × 28 − 1.5 × 28 = −392, a loss in hryvnia in spite of a profit in dollars.
        Assert.Equal(new PeriodSales("600", "16800", "700", "16450", "1.5", "42", "98.5", "-392"), report.Sales);
        Assert.Equal(
        [
            new(2019, "18", "9", "5", new("0", "0", "0.00", "0.00", "0.00"), null, null, new("120", "120", "10.80", "6.00", "16.80"), "16.80"),
            new(2020, "18", "9", "1.5", new("-392", "0", "0.00", "0.00", "0.00"), null, null, new("50", "50", "4.50", "0.75", "5.25"), "5.25"),
        ], report.Years);
        Assert.Equal("22.05", report.TotalTaxUah);

        // Every year has its own list, because every year has its own tax return.
        var all = (await TaxReportAsync(owner, $"from=2019-01-01&to=2020-12-31&portfolioId={portfolio.Id}")).Report!;
        Assert.Equal([(2019, new("50700.00", "44013.00", "6687.00")), (2020, new PeriodAssetAmounts("16450.00", "16842.00", "-392.00"))],
            all.AssetSales.Select(year => (year.Year, year.Total)));
        Assert.Equal([(2019, new("15", "385", "2.25")), (2020, new PeriodDividends("2", "50", "0"))],
            all.AssetDividends.Select(year => (year.Year, year.Total)));
    }

    [Fact]
    public async Task TaxReportListsEachAssetOnceAndRoundsLikeTheForm()
    {
        using var owner = await CreateActorAsync();
        var first = await CreatePortfolioAsync(owner, "First");
        var second = await CreatePortfolioAsync(owner, "Second");
        string unique = Guid.CreateVersion7().ToString("N")[..18];
        var shared = new Instrument(Guid.CreateVersion7(), "PA" + unique, "Invented fund", InstrumentType.Etf, "USD");
        var other = new Instrument(Guid.CreateVersion7(), "PB" + unique, "Invented company", InstrumentType.Stock, "USD");
        // The other asset comes first here and last in the report.
        await SeedTradesAsync(owner.AccountId, first.Id, other,
            (TradeSide.Buy, "2011-03-07T12:00:00Z", 1m, 1.1m, 0.1m, 8.0045m), (TradeSide.Sell, "2011-04-05T12:00:00Z", 1m, 1.1m, 0.1m, 8.0155m));
        foreach (var portfolio in new[] { first, second })
        {
            await SeedTradesAsync(owner.AccountId, portfolio.Id, shared,
                (TradeSide.Buy, "2011-03-07T12:00:00Z", 1m, 1.2m, 0m, 8.0045m), (TradeSide.Sell, "2011-04-05T12:00:00Z", 1m, 2.1m, 0m, 8.0155m));
        }

        await SaveTaxRatesAsync(owner, 2011, "18", "5", "9");
        var report = (await TaxReportAsync(owner, "from=2011-01-01&to=2011-12-31")).Report!;
        var year = Assert.Single(report.AssetSales);
        Assert.Equal(
        [
            // 2 × 2.1 × 8.0155 = 33.6651 and 2 × 1.2 × 8.0045 = 19.2108. The exact result would be 14.45.
            new(shared.Symbol, "Invented fund", new("33.67", "19.21", "14.46")),
            // 1.1 × 8.0155 = 8.81705 and 1.1 × 8.0045 + 0.1 × 8.0045 + 0.1 × 8.0155 = 10.40695
            new(other.Symbol, "Invented company", new("8.82", "10.41", "-1.59")),
        ], year.Assets);
        // The form adds its rounded lines. The tax uses the exact result.
        Assert.Equal(new PeriodAssetAmounts("42.49", "29.62", "12.87"), year.Total);
        Assert.Equal("12.8644", report.Sales.ProfitUah);
    }

    [Fact]
    public async Task TaxReportAddsTheDividendsOfEachAssetExactly()
    {
        using var owner = await CreateActorAsync();
        var first = await CreatePortfolioAsync(owner, "First");
        var second = await CreatePortfolioAsync(owner, "Second");
        string unique = Guid.CreateVersion7().ToString("N")[..18];
        var shared = new Instrument(Guid.CreateVersion7(), "PD" + unique, "Invented fund", InstrumentType.Etf, "USD");
        var other = new Instrument(Guid.CreateVersion7(), "PC" + unique, "Invented company", InstrumentType.Stock, "USD");
        foreach (var asset in new[] { shared, other })
        {
            await SeedTradesAsync(owner.AccountId, first.Id, asset, (TradeSide.Buy, "2016-02-01T12:00:00Z", 1m, 10m, 0m, 26.1111m));
        }
        await SeedRatesAsync(("2016-03-01", 26.3333m), ("2016-04-01", 25.1115m));
        await SaveDividendsAsync(owner, first.Id, [(null, "1", "0", "2016-03-01T12:00:00Z"), (shared.Id, "0.85", "0.15", "2016-03-01T12:00:00Z"),
            (other.Id, "0.33", "0", "2016-04-01T12:00:00Z"), (shared.Id, "0.17", "0.03", "2016-04-01T12:00:00Z")]);
        await SaveDividendsAsync(owner, second.Id, [(shared.Id, "0.85", "0.15", "2016-03-01T12:00:00Z")]);
        await SaveTaxRatesAsync(owner, 2016, "18", "5", "9");

        var report = (await TaxReportAsync(owner, "from=2016-01-01&to=2016-12-31")).Report!;
        var year = Assert.Single(report.AssetDividends);
        Assert.Equal(
        [
            // 0.33 × 25.1115
            new(other.Symbol, "Invented company", new("0.33", "8.286795", "0")),
            // Both portfolios: 2 × 1 × 26.3333 + 0.2 × 25.1115
            new(shared.Symbol, "Invented fund", new("2.2", "57.6889", "0.33")),
            new(null, null, new("1", "26.3333", "0")),
        ], year.Assets);
        // Nothing is rounded, so the total is exactly the income that is taxed.
        Assert.Equal(new PeriodDividends("3.53", "92.308995", "0.33"), year.Total);
        Assert.Equal((year.Total, year.Total.BeforeTaxUah), (report.Dividends, Assert.Single(report.Years).Dividends.IncomeUah));
        Assert.Empty(report.AssetSales);

        var alone = (await TaxReportAsync(owner, $"from=2016-01-01&to=2016-12-31&portfolioId={second.Id}")).Report!;
        Assert.Equal([new(shared.Symbol, "Invented fund", new("1", "26.3333", "0.15"))], Assert.Single(alone.AssetDividends).Assets);
    }

    [Fact]
    public async Task TaxReportOfAllPortfoliosAddsThemBeforeTheTax()
    {
        using var owner = await CreateActorAsync();
        var main = await CreatePortfolioAsync(owner, "B main");
        var archived = await CreatePortfolioAsync(owner, "A archived");
        await CreatePortfolioAsync(owner, "Empty");
        await SeedMainAsync(owner, main.Id);
        // 300 × 26 − 500 × 28 = −6200
        await SeedTradesAsync(owner.AccountId, archived.Id, null,
            (TradeSide.Buy, "2019-01-10T12:00:00Z", 1m, 500m, 0m, 28m), (TradeSide.Sell, "2019-05-15T12:00:00Z", 1m, 300m, 0m, 26m));
        using var archive = await owner.SendAsync(HttpMethod.Post, $"/api/portfolios/{archived.Id}/archive");
        archive.EnsureSuccessStatusCode();
        await SaveTaxRatesAsync(owner, 2019, "18", "5", "9");

        var report = (await TaxReportAsync(owner, Year2019)).Report!;
        Assert.Equal([("A archived", true, "-6200"), ("B main", false, "6687")],
            report.Portfolios.Select(item => (item.Name, item.IsArchived, item.Sales.ProfitUah)));
        // 6687 − 6200 = 487 is taxed once. Two separate reports would give 1538.01 on the sales.
        Assert.Equal(new PeriodTaxYear(2019, "18", "9", "5", new("487", "487", "87.66", "24.35", "112.01"), "0", "0",
            new("385", "385", "34.65", "19.25", "53.90"), "165.91"), Assert.Single(report.Years));
        Assert.Equal(("487", "165.91"), (report.Sales.ProfitUah, report.TotalTaxUah));
        var alone = (await TaxReportAsync(owner, $"{Year2019}&portfolioId={archived.Id}")).Report!;
        Assert.Equal(("0.00", "-6200"), (alone.TotalTaxUah, Assert.Single(alone.Years).NextYearsLossUah));
    }

    [Fact]
    public async Task TaxReportUsesUpEarlierLossesInWholeYears()
    {
        using var owner = await CreateActorAsync();
        var portfolio = await CreatePortfolioAsync(owner, "Losses");
        // One unit of five is sold each time: −100, +60, nothing in 2016, +500 and +100 hryvnias.
        await SeedTradesAsync(owner.AccountId, portfolio.Id, null,
            (TradeSide.Buy, "2014-03-03T12:00:00Z", 5m, 100m, 0m, 10m), (TradeSide.Sell, "2014-06-03T12:00:00Z", 1m, 90m, 0m, 10m),
            (TradeSide.Sell, "2015-06-03T12:00:00Z", 1m, 106m, 0m, 10m), (TradeSide.Sell, "2017-06-05T12:00:00Z", 1m, 150m, 0m, 10m),
            (TradeSide.Sell, "2018-06-04T12:00:00Z", 1m, 110m, 0m, 10m));
        await SeedRatesAsync(("2016-08-05", 10m));
        await SaveDividendsAsync(owner, portfolio.Id, null, ("10", "0", "2016-08-05T12:00:00Z"));
        foreach (int year in new[] { 2014, 2015, 2016, 2017, 2018 }) { await SaveTaxRatesAsync(owner, year, "18", "5", "9"); }

        PeriodTax none = new("0", "0", "0.00", "0.00", "0.00");
        PeriodTaxYear[] expected =
        [
            new(2014, "18", "9", "5", none with { IncomeUah = "-100" }, "0", "-100", none, "0.00"),
            new(2015, "18", "9", "5", none with { IncomeUah = "60" }, "-100", "-40", none, "0.00"),
            // The loss never reduces the tax on dividends.
            new(2016, "18", "9", "5", none, "-40", "-40", new("100", "100", "9.00", "5.00", "14.00"), "14.00"),
            // 500 − 40 = 460
            new(2017, "18", "9", "5", new("500", "460", "82.80", "23.00", "105.80"), "-40", "0", none, "105.80"),
            new(2018, "18", "9", "5", new("100", "100", "18.00", "5.00", "23.00"), "0", "0", none, "23.00"),
        ];
        var all = (await TaxReportAsync(owner, "from=2014-01-01&to=2018-12-31")).Report!;
        Assert.Equal(expected, all.Years);
        Assert.Equal(("142.80", "560"), (all.TotalTaxUah, all.Sales.ProfitUah));
        foreach (var year in expected)
        {
            Assert.Equal(year, Assert.Single((await TaxReportAsync(owner, $"from={year.Year}-01-01&to={year.Year}-12-31")).Report!.Years));
        }

        // The loss counts even when the sale itself is before the period.
        var later = (await TaxReportAsync(owner, "from=2014-07-01&to=2015-12-31")).Report!;
        Assert.Equal((expected[1], "60"), (Assert.Single(later.Years), later.Sales.ProfitUah));
        // A part of a year is only an estimate without earlier losses.
        var part = Assert.Single((await TaxReportAsync(owner, "from=2017-01-02&to=2017-12-31")).Report!.Years);
        Assert.Equal(new(2017, "18", "9", "5", new("500", "500", "90.00", "25.00", "115.00"), null, null, none, "115.00"), part);
    }

    [Fact]
    public async Task TaxReportAmountsHaveNoDivisionRemainders()
    {
        using var owner = await CreateActorAsync();
        var portfolio = await CreatePortfolioAsync(owner, "Thirds");
        // The fees of 1 USD cannot be shared between 3 or 7 units without a remainder.
        await SeedTradesAsync(owner.AccountId, portfolio.Id, null,
            (TradeSide.Buy, "2013-02-04T12:00:00Z", 3m, 10m, 1m, 8m), (TradeSide.Buy, "2013-02-05T12:00:00Z", 4m, 10m, 1m, 8m),
            (TradeSide.Sell, "2013-03-04T12:00:00Z", 1m, 10m, 0m, 8m), (TradeSide.Sell, "2013-03-05T12:00:00Z", 6m, 11m, 1m, 8m));
        await SaveTaxRatesAsync(owner, 2013, "18", "5", "9");
        var report = (await TaxReportAsync(owner, "from=2013-01-01&to=2013-12-31")).Report!;
        // (76 − 70 − 3) × 8
        Assert.Equal(new PeriodSales("70", "560", "76", "608", "3", "24", "3", "24"), report.Sales);
        Assert.Equal(["0.3333333333", "1", "1.6666666667"], report.Portfolios[0].SaleRows.Select(row => row.Amounts.FeesUsd));
    }

    [Fact]
    public async Task TaxReportFollowsSplitsAndEarlierSales()
    {
        using var owner = await CreateActorAsync();
        var portfolio = await CreatePortfolioAsync(owner, "Split");
        var asset = new Instrument(Guid.CreateVersion7(), "PS" + Guid.CreateVersion7().ToString("N")[..18], "Invented asset", InstrumentType.Stock, "USD");
        // The last purchase has no rate. It is later than every sale, so the report does not need one.
        await SeedTradesAsync(owner.AccountId, portfolio.Id, asset,
            (TradeSide.Buy, "2008-01-10T12:00:00Z", 2m, 300m, 3m, 5m), (TradeSide.Sell, "2008-03-10T12:00:00Z", 2m, 110m, 1m, 5m),
            (TradeSide.Sell, "2009-04-10T12:00:00Z", 3m, 120m, 0.5m, 8m), (TradeSide.Buy, "2009-05-11T12:00:00Z", 1m, 90m, 0m, null));
        await using (var scope = fixture.Services.CreateAsyncScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
            StockSplit wrong = Split("2008-02-01T12:00:00Z", 10m);
            wrong.Supersede();
            db.StockSplits.AddRange(wrong, Split("2008-02-01T12:00:00Z", 3m), Split("2009-06-01T12:00:00Z", 2m));
            await db.SaveChangesAsync();
        }
        await SaveTaxRatesAsync(owner, 2009, "18", "5", "9");

        var report = (await TaxReportAsync(owner, $"from=2009-01-01&to=2009-12-31&portfolioId={portfolio.Id}")).Report!;
        var row = Assert.Single(report.Portfolios[0].SaleRows);
        Assert.Equal(("3", new DateOnly(2008, 1, 10)), (row.Quantity, row.BoughtOn));
        // 2 units became 6, and 2 of them were sold in 2008. 3 of the last 4 units cost 300 USD and 1.5 USD of the purchase fee.
        // 360 × 8 − 300 × 5 − 1.5 × 5 − 0.5 × 8 = 1368.5
        Assert.Equal(new PeriodSales("300", "1500", "360", "2880", "2", "11.5", "58", "1368.5"), report.Sales);
        // 246.33 + 68.425
        Assert.Equal("314.76", report.TotalTaxUah);

        StockSplit Split(string at, decimal units) =>
            new(Guid.CreateVersion7(), asset.Id, DateTimeOffset.Parse(at, CultureInfo.InvariantCulture), units, 1m);
    }

    [Fact]
    public async Task TaxReportReadsEverythingFromOneMoment()
    {
        using var owner = await CreateActorAsync();
        var portfolio = await CreatePortfolioAsync(owner, "One moment");
        await SeedMainAsync(owner, portfolio.Id);
        await using var scope = fixture.Services.CreateAsyncScope();
        string connection = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>().Database.GetConnectionString()!;
        var pause = new PortfolioReadPause();
        await using var isolated = new ApplicationDbContext(
            new DbContextOptionsBuilder<ApplicationDbContext>().UseNpgsql(connection).AddInterceptors(pause).Options);
        var repository = new PeriodTaxRepository(isolated, new PortfolioCashRepository(isolated));
        var loading = repository.LoadAsync(owner.AccountId, portfolio.Id, DateTimeOffset.UtcNow, CancellationToken.None);
        try
        {
            await pause.Entered.Task.WaitAsync(TimeSpan.FromSeconds(10));
            await SeedTradesAsync(owner.AccountId, portfolio.Id, null, (TradeSide.Buy, "2020-01-02T12:00:00Z", 1m, 10m, 0m, null));
            await SaveTaxRatesAsync(owner, 2019, "18", "5", "9");
        }
        finally { pause.Release.TrySetResult(); }

        var before = (await loading.WaitAsync(TimeSpan.FromSeconds(10)))!;
        Assert.Equal((4, 0), (Assert.Single(before.Portfolios).Ledger.Trades.Count, before.TaxRates.Count));
        var after = (await repository.LoadAsync(owner.AccountId, portfolio.Id, DateTimeOffset.UtcNow, CancellationToken.None))!;
        Assert.Equal((5, 1), (Assert.Single(after.Portfolios).Ledger.Trades.Count, after.TaxRates.Count));
    }

    [Fact]
    public async Task TaxReportNamesPortfoliosWithoutNbuRates()
    {
        using var owner = await CreateActorAsync();
        var portfolio = await CreatePortfolioAsync(owner, "No rates");
        // The purchase was long before the period, but the sale needs its rate.
        await SeedTradesAsync(owner.AccountId, portfolio.Id, null,
            (TradeSide.Buy, "2016-02-03T12:00:00Z", 2m, 10m, 0m, null), (TradeSide.Sell, "2019-06-03T12:00:00Z", 1m, 12m, 0m, 26m));
        await SaveDividendsAsync(owner, portfolio.Id, null, ("3", "0", "2017-07-04T12:00:00Z"), ("3", "0", "2019-08-06T12:00:00Z"));
        await SaveTaxRatesAsync(owner, 2019, "18", "5", "9");

        foreach (string scope in new[] { "", $"&portfolioId={portfolio.Id}" })
        {
            var result = await TaxReportAsync(owner, Year2019 + scope);
            Assert.Null(result.Report);
            Assert.Equal([new(portfolio.Id, "No rates", false, 1, 1)], result.MissingRates);
        }

        // Trades and dividends outside the period do not matter.
        Assert.Equal("0.00", (await TaxReportAsync(owner, "from=2019-09-01&to=2019-12-31")).Report!.TotalTaxUah);
    }

    [Fact]
    public async Task TaxReportYearsStartWithTheFirstRecord()
    {
        using var owner = await CreateActorAsync();
        using var other = await CreateActorAsync();
        int now = DateTime.UtcNow.Year;
        Task<List<int>?> YearsAsync() => owner.Client.GetFromJsonAsync<List<int>>("/api/tax-report/years");
        static IEnumerable<int> Since(int first, int now) => Enumerable.Range(first, now - first + 1).Reverse();
        Assert.Equal([now, now - 1], await YearsAsync());

        var portfolio = await CreatePortfolioAsync(owner, "Years");
        // It is already 2020 in UTC, but the broker recorded 2019.
        await SeedTradesAsync(owner.AccountId, portfolio.Id, null, (TradeSide.Buy, "2019-12-31T23:00:00-05:00", 1m, 100m, 0m, null));
        Assert.Equal(Since(2019, now), await YearsAsync());
        await SaveDividendsAsync(owner, portfolio.Id, null, ("1", "0", "2018-06-01T12:00:00Z"));
        Assert.Equal(Since(2018, now), await YearsAsync());
        await SaveTaxRatesAsync(owner, 2016, "18", "5", "9");
        Assert.Equal(Since(2016, now), await YearsAsync());

        // An older trade without a recorded date uses its UTC date. A replaced one does not count.
        await using (var scope = fixture.Services.CreateAsyncScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
            Guid asset = await db.InvestmentTransactions.Where(item => item.PortfolioId == portfolio.Id).Select(item => item.InstrumentId).SingleAsync();
            InvestmentTransaction Old(int year) => new(Guid.CreateVersion7(), portfolio.Id, asset, null, TradeSide.Buy,
                new(year, 5, 1, 12, 0, 0, TimeSpan.Zero), 1m, 100m, 0m);
            var replaced = Old(2012);
            replaced.Supersede();
            db.AddRange(Old(2014), replaced);
            await db.SaveChangesAsync();
        }
        Assert.Equal(Since(2014, now), await YearsAsync());

        Assert.Equal([now, now - 1], await other.Client.GetFromJsonAsync<List<int>>("/api/tax-report/years"));
        using var anonymous = await fixture.Client.GetAsync("/api/tax-report/years");
        Assert.Equal(HttpStatusCode.Unauthorized, anonymous.StatusCode);
    }

    [Fact]
    public async Task TaxReportIsPrivateAndChecksItsDates()
    {
        using var owner = await CreateActorAsync();
        using var other = await CreateActorAsync();
        var portfolio = await CreatePortfolioAsync(owner, "Private report");
        await SeedMainAsync(owner, portfolio.Id);
        using var anonymous = await fixture.Client.GetAsync("/api/tax-report?" + Year2019);
        Assert.Equal(HttpStatusCode.Unauthorized, anonymous.StatusCode);
        using var foreign = await other.Client.GetAsync($"/api/tax-report?{Year2019}&portfolioId={portfolio.Id}");
        Assert.Equal(HttpStatusCode.NotFound, foreign.StatusCode);
        Assert.Empty((await TaxReportAsync(other, Year2019)).Report!.Portfolios);

        int year = DateTime.UtcNow.Year;
        foreach (string dates in new[] { "", "from=2019-01-01", "from=2019-12-31&to=2019-01-01", "from=1999-12-31&to=2019-12-31",
            $"from={year}-01-01&to={year + 1}-01-01", "from=2019-02-29&to=2019-12-31", Year2019 + "&portfolioId=main" })
        {
            using var response = await owner.Client.GetAsync("/api/tax-report?" + dates);
            Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        }
        using var current = await owner.Client.GetAsync($"/api/tax-report?from={year}-01-01&to={year}-12-31");
        Assert.Equal(HttpStatusCode.OK, current.StatusCode);
        Assert.True(current.Headers.CacheControl!.NoStore);
    }

    /// <summary>Holds the first query of a report until the test lets it go on.</summary>
    private sealed class PortfolioReadPause : DbCommandInterceptor
    {
        public TaskCompletionSource Entered { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public TaskCompletionSource Release { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

        public override async ValueTask<DbDataReader> ReaderExecutedAsync(DbCommand command, CommandExecutedEventData eventData,
            DbDataReader result, CancellationToken cancellationToken = default)
        {
            if (command.CommandText.Contains("FROM portfolios", StringComparison.Ordinal) && Entered.TrySetResult())
            { await Release.Task.WaitAsync(TimeSpan.FromSeconds(15), cancellationToken); }
            return result;
        }
    }

    private async Task<string> SeedMainAsync(Actor owner, Guid portfolioId)
    {
        var asset = new Instrument(Guid.CreateVersion7(), "P" + Guid.CreateVersion7().ToString("N")[..20], "Invented asset", InstrumentType.Etf, "USD");
        await SeedTradesAsync(owner.AccountId, portfolioId, asset,
            (TradeSide.Buy, "2018-12-20T12:00:00Z", 10m, 100m, 2m, 27m),
            (TradeSide.Buy, "2019-02-01T12:00:00Z", 10m, 120m, 3m, 28m),
            (TradeSide.Sell, "2019-03-01T12:00:00Z", 15m, 130m, 4.5m, 26m),
            (TradeSide.Sell, "2020-01-01T00:30:00+02:00", 5m, 140m, 0m, 23.5m));
        await SeedRatesAsync(("2019-04-10", 26.5m), ("2019-12-31", 24m), ("2020-01-15", 25m));
        await SaveDividendsAsync(owner, portfolioId, asset.Id, ("8.5", "1.5", "2019-04-10T12:00:00Z"),
            // January 1 in UTC would be wrong here: the broker's date counts.
            ("4.25", "0.75", "2019-12-31T23:30:00-05:00"), ("2", "0", "2020-01-15T12:00:00Z"));
        return asset.Symbol;
    }

    private async Task SeedTradesAsync(Guid accountId, Guid portfolioId, Instrument? asset,
        params (TradeSide Side, string At, decimal Quantity, decimal Price, decimal Fee, decimal? Rate)[] trades)
    {
        asset ??= new Instrument(Guid.CreateVersion7(), "P" + Guid.CreateVersion7().ToString("N")[..20], "Invented asset", InstrumentType.Etf, "USD");
        await SeedRatesAsync(trades.Where(trade => trade.Rate is not null).Select(trade => (trade.At[..10], trade.Rate!.Value)).ToArray());
        await using var scope = fixture.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
        if (!await db.Instruments.AnyAsync(item => item.Id == asset.Id)) { db.Instruments.Add(asset); }
        foreach (var (side, at, quantity, price, fee, rate) in trades)
        {
            var trade = new InvestmentTransaction(Guid.CreateVersion7(), portfolioId, asset.Id, null, side,
                DateTimeOffset.Parse(at, CultureInfo.InvariantCulture).ToUniversalTime(), quantity, price, fee, executedAtOriginal: at);
            var date = DateOnly.Parse(at[..10], CultureInfo.InvariantCulture);
            if (rate is not null)
            {
                trade.ResolveExchangeRate(await db.ExchangeRates.SingleAsync(item => item.EffectiveDate == date && item.Source == NbuRateSource.Key),
                    date, TradeRatePolicy.Version, accountId, DateTimeOffset.UtcNow);
            }
            db.InvestmentTransactions.Add(trade);
        }
        await db.SaveChangesAsync();
    }

    private async Task SeedRatesAsync(params (string Date, decimal Rate)[] rates)
    {
        await using var scope = fixture.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
        foreach (var (text, rate) in rates.Distinct())
        {
            var date = DateOnly.Parse(text, CultureInfo.InvariantCulture);
            var known = await db.ExchangeRates.SingleOrDefaultAsync(item => item.EffectiveDate == date && item.Source == NbuRateSource.Key);
            if (known is null)
            {
                db.ExchangeRates.Add(new(Guid.CreateVersion7(), "USD", date, rate, NbuRateSource.Key, DateTimeOffset.UtcNow, date,
                    "https://bank.gov.ua/test-fixture", Convert.ToHexString(SHA256.HashData("[]"u8)), "[]"));
            }
            else { Assert.Equal(rate, known.RateToUah); }
        }
        await db.SaveChangesAsync();
    }

    private static Task SaveDividendsAsync(Actor owner, Guid portfolioId, Guid? assetId,
        params (string Received, string Withheld, string At)[] dividends) =>
        SaveDividendsAsync(owner, portfolioId, dividends.Select(item => (assetId, item.Received, item.Withheld, item.At)).ToArray());

    private static async Task SaveDividendsAsync(Actor owner, Guid portfolioId, (Guid? AssetId, string Received, string Withheld, string At)[] dividends)
    {
        using var saved = await owner.SendAsync(HttpMethod.Put, $"/api/portfolios/{portfolioId}/performance/cash",
            new CashStatementInput(0, "2016-01-01T00:00:00Z", "0", null, "2020-06-01T00:00:00Z",
                dividends.Select(item => new CashMovementInput(CashMovementKind.NetDividend, item.Received, item.At, item.AssetId, item.Withheld)).ToList()));
        Assert.True(saved.IsSuccessStatusCode, await saved.Content.ReadAsStringAsync());
    }

    private static async Task SaveTaxRatesAsync(Actor owner, int year, string income, string military, string dividends)
    {
        using var saved = await owner.SendAsync(HttpMethod.Post, $"/api/tax-settings/{year}", new SaveTaxSettingsInput(income, military, dividends));
        saved.EnsureSuccessStatusCode();
    }

    private static async Task<PeriodTaxResult> TaxReportAsync(Actor owner, string query)
    {
        using var response = await owner.Client.GetAsync("/api/tax-report?" + query);
        Assert.True(response.IsSuccessStatusCode, await response.Content.ReadAsStringAsync());
        return (await response.Content.ReadFromJsonAsync<PeriodTaxResult>())!;
    }
}
