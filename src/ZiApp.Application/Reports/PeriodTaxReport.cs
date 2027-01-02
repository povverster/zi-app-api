using ZiApp.Application.Ledger;
using ZiApp.Application.Portfolios;
using ZiApp.Domain.TaxReports;

namespace ZiApp.Application.Reports;

/// <summary>Amounts keep ten decimals. Only the taxes are rounded further, each to two decimals.</summary>
/// <param name="Report">Null while rates are missing.</param>
/// <param name="MissingRates">Portfolios whose sales or dividends need an NBU rate first.</param>
/// <param name="YearsWithoutTaxRates">Years with income for which the owner has saved no tax rates.</param>
public sealed record PeriodTaxResult(PeriodTaxReport? Report, IReadOnlyList<PeriodMissingRates> MissingRates,
    IReadOnlyList<int> YearsWithoutTaxRates);

/// <param name="Trades">Sales in the period and all earlier trades of the same assets. A period with a whole year needs all earlier sales.</param>
public sealed record PeriodMissingRates(Guid PortfolioId, string PortfolioName, bool IsArchived, int Trades, int Dividends);

/// <param name="Years">The tax of every calendar year with income, oldest first.</param>
/// <param name="AssetSales">The sales of every calendar year by asset, oldest first. Years without sales are left out.</param>
/// <param name="AssetDividends">The dividends of every calendar year by asset, oldest first. Years without dividends are left out.</param>
public sealed record PeriodTaxReport(DateOnly From, DateOnly To, DateTimeOffset GeneratedAtUtc, PeriodSales Sales,
    PeriodDividends Dividends, IReadOnlyList<PeriodTaxYear> Years, IReadOnlyList<PeriodAssetYear> AssetSales,
    IReadOnlyList<PeriodDividendYear> AssetDividends, string TotalTaxUah, IReadOnlyList<PeriodPortfolio> Portfolios);

/// <param name="FeesUah">The purchase fee at the purchase rate and the sale fee at the sale rate.</param>
public sealed record PeriodSales(string CostUsd, string CostUah, string ProceedsUsd, string ProceedsUah, string FeesUsd, string FeesUah,
    string ProfitUsd, string ProfitUah);

/// <param name="WithheldUsd">Tax withheld abroad. It does not reduce the tax in the report.</param>
public sealed record PeriodDividends(string BeforeTaxUsd, string BeforeTaxUah, string WithheldUsd);

/// <param name="EarlierLossUah">The loss left from earlier years, zero or negative. It reduces the income from sales before the tax.
/// Null when the period covers only a part of the year: earlier losses are then left out.</param>
/// <param name="NextYearsLossUah">The loss left for later years, zero or negative. Null for a part of a year.</param>
public sealed record PeriodTaxYear(int Year, string InvestmentIncomePercent, string DividendIncomePercent, string MilitaryPercent,
    PeriodTax Sales, string? EarlierLossUah, string? NextYearsLossUah, PeriodTax Dividends, string TotalUah);

/// <param name="IncomeUah">Negative for a loss, which is taxed as zero and never reduces the tax on dividends.</param>
/// <param name="TaxableUah">The income after the loss of earlier years, never below zero.</param>
public sealed record PeriodTax(string IncomeUah, string TaxableUah, string TaxUah, string MilitaryUah, string TotalUah);

/// <summary>The sales of a year as appendix Ф1 of the tax return lists them. The form rounds every line and adds the rounded amounts,
/// so this total can differ from the exact result of the year by some hundredths.</summary>
public sealed record PeriodAssetYear(int Year, IReadOnlyList<PeriodAsset> Assets, PeriodAssetAmounts Total);

/// <summary>All sales of one asset in the year, in all portfolios of the report.</summary>
public sealed record PeriodAsset(string Symbol, string Name, PeriodAssetAmounts Amounts);

/// <param name="CostUah">The purchase cost with the fees of the purchase and the sale.</param>
/// <param name="ProfitUah">The two other amounts subtracted, negative for a loss.</param>
public sealed record PeriodAssetAmounts(string ProceedsUah, string CostUah, string ProfitUah);

/// <param name="Total">The exact sum, which is the income from dividends in <see cref="PeriodTaxYear"/>.</param>
public sealed record PeriodDividendYear(int Year, IReadOnlyList<PeriodAssetDividends> Assets, PeriodDividends Total);

/// <summary>All dividends of one asset in the year, in all portfolios of the report.</summary>
/// <param name="Symbol">Null for dividends entered by hand without an asset, which come last.</param>
public sealed record PeriodAssetDividends(string? Symbol, string? Name, PeriodDividends Amounts);

/// <param name="DividendsFrom">Dividends up to this day may be missing. Null when the cash statement opens with nothing.</param>
/// <param name="DividendsThrough">Dividends after this day may be missing. Null when none are confirmed.</param>
public sealed record PeriodPortfolio(Guid Id, string Name, bool IsArchived, DateOnly? DividendsFrom, DateOnly? DividendsThrough,
    PeriodSales Sales, PeriodDividends Dividends, IReadOnlyList<PeriodSale> SaleRows, IReadOnlyList<PeriodDividend> DividendRows);

/// <summary>A sold part of one purchase. A sale of several purchases has a row for each of them.</summary>
public sealed record PeriodSale(Guid SaleTradeId, Guid PurchaseTradeId, string Symbol, string Name, DateOnly SoldOn, string SaleRate,
    DateOnly BoughtOn, string PurchaseRate, string Quantity, PeriodSales Amounts);

/// <param name="Symbol">Null for a dividend entered by hand without an asset.</param>
/// <param name="RateToUah">Null only for a tax refund, which has nothing before tax.</param>
public sealed record PeriodDividend(DateOnly Date, string? Symbol, string? Name, string BeforeTaxUsd, string? RateToUah,
    string BeforeTaxUah, string WithheldUsd);

public sealed record PeriodSource(HoldingsLedger Ledger, DividendOverview Dividends);

/// <param name="TaxRates">The latest saved rates of each year.</param>
public sealed record PeriodSources(IReadOnlyList<PeriodSource> Portfolios, IReadOnlyDictionary<int, TaxSettingsRevision> TaxRates);

public interface IPeriodTaxRepository
{
    /// <param name="portfolioId">Null for all portfolios, also archived ones.</param>
    /// <returns>Null when the portfolio is not the owner's.</returns>
    Task<PeriodSources?> LoadAsync(Guid ownerId, Guid? portfolioId, DateTimeOffset now, CancellationToken cancellationToken);

    /// <returns>The earliest year with a trade, a dividend or saved tax rates. Null when there are none.</returns>
    Task<int?> FirstYearAsync(Guid ownerId, CancellationToken cancellationToken);
}
