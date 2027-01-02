using System.Globalization;

using ZiApp.Application.ExchangeRates;
using ZiApp.Application.Ledger;
using ZiApp.Application.Portfolios;
using ZiApp.Domain.Tax;
using ZiApp.Domain.TaxReports;

namespace ZiApp.Application.Reports;

/// <summary>Calculates the tax report of a period. The report is never stored.</summary>
public static class PeriodTaxReportBuilder
{
    public static PeriodTaxResult Build(PeriodSources sources, DateOnly from, DateOnly to, DateTimeOffset now)
    {
        ArgumentNullException.ThrowIfNull(sources);
        // The losses of all earlier years reduce the tax of a whole year, so their sales are needed too.
        bool hasWholeYear = Enumerable.Range(from.Year, to.Year - from.Year + 1).Any(year => IsWhole(year, from, to));
        var since = hasWholeYear ? DateOnly.MinValue : from;
        var inputs = sources.Portfolios.Select(source => (Source: source, Prepared: TaxReportBuilder.Prepare(source.Ledger, since, to),
            // The overview lists the newest payment first.
            Payments: source.Dividends.Payments.Where(item => item.Date >= from && item.Date <= to).Reverse().ToList())).ToList();
        var missing = inputs.Select(item => new PeriodMissingRates(item.Source.Ledger.Portfolio.Id, item.Source.Ledger.Portfolio.Name,
                item.Source.Ledger.Portfolio.IsArchived, item.Prepared.Trades.Count(trade => !TradeRatePolicy.HasVerifiedRate(trade)),
                item.Payments.Count(payment => payment.BeforeTaxUah is null)))
            .Where(item => item.Trades + item.Dividends > 0).ToList();
        if (missing.Count > 0) { return new(null, missing, []); }

        var history = inputs.Select(item => Sales(item.Source.Ledger, item.Prepared, since, to)).ToList();
        var results = history.SelectMany(list => list).GroupBy(sale => sale.SoldOn.Year)
            .ToDictionary(group => group.Key, group => Exact(group.Sum(sale => sale.Match.ProfitUah)));
        var parts = inputs.Select((item, index) => new Part(item.Source, history[index].Where(sale => sale.SoldOn >= from).ToList(), item.Payments)).ToList();
        var sales = parts.SelectMany(part => part.Sales).ToLookup(sale => sale.SoldOn.Year);
        var payments = parts.SelectMany(part => part.Payments).ToLookup(payment => payment.Date.Year);
        var years = sales.Select(group => group.Key).Union(payments.Select(group => group.Key)).Order().ToList();
        var unknown = years.Where(year => !sources.TaxRates.ContainsKey(year)).ToList();
        if (unknown.Count > 0) { return new(null, [], unknown); }

        var taxes = years.Select(year => Tax(year, sources.TaxRates[year], sales[year], payments[year],
            IsWhole(year, from, to) ? EarlierLoss(results, year) : null)).ToList();
        var portfolios = parts.Select(Details).ToList();
        var dividends = portfolios.SelectMany(portfolio => portfolio.DividendRows).ToList();
        return new(new(from, to, now, Total(parts.SelectMany(part => part.Sales)), Total(dividends), taxes,
            sales.OrderBy(group => group.Key).Select(ByAsset).ToList(),
            dividends.GroupBy(row => row.Date.Year).OrderBy(group => group.Key).Select(ByAsset).ToList(),
            Money(taxes.Sum(tax => Amount(tax.TotalUah))), portfolios), [], []);
    }

    private static bool IsWhole(int year, DateOnly from, DateOnly to) => from <= new DateOnly(year, 1, 1) && to >= new DateOnly(year, 12, 31);

    /// <summary>A loss reduces the results of the following years until it is used up. A profit is never kept for later.</summary>
    private static decimal EarlierLoss(Dictionary<int, decimal> results, int year) => results.Where(item => item.Key < year)
        .OrderBy(item => item.Key).Aggregate(0m, (loss, item) => Math.Min(loss + item.Value, 0m));

    private static List<Sale> Sales(HoldingsLedger ledger, PreparedReport prepared, DateOnly from, DateOnly to)
    {
        var trades = prepared.Trades.ToDictionary(trade => trade.Id);
        var dates = prepared.Inputs.Trades.ToDictionary(trade => trade.Id, trade => trade.BrokerDate);
        return TaxReportBuilder.Matches(ledger, prepared, from, to).Select(item =>
            {
                var sale = trades[Guid.Parse(item.Match.SaleId)];
                var purchase = trades[Guid.Parse(item.Match.PurchaseLotId)];
                return (sale.ExecutedAtUtc, Sale: new Sale(dates[sale.Id], sale.InstrumentId, item.Match, new(sale.Id, purchase.Id, sale.Instrument.Symbol,
                    sale.Instrument.Name, dates[sale.Id], LedgerDecimal.Format(sale.ExchangeRate!.RateToUah), dates[purchase.Id],
                    LedgerDecimal.Format(purchase.ExchangeRate!.RateToUah), LedgerDecimal.Format(item.Match.MatchedQuantity), Total([item.Match]))));
            })
            // The sort is stable, so the parts of one sale stay in the order of their purchases.
            .OrderBy(item => item.Sale.SoldOn).ThenBy(item => item.ExecutedAtUtc).Select(item => item.Sale).ToList();
    }

    /// <summary>Rounds like the form: the amounts of an asset first, and then only whole hundredths are added.</summary>
    private static PeriodAssetYear ByAsset(IGrouping<int, Sale> year)
    {
        var assets = year.GroupBy(sale => sale.InstrumentId).Select(sales => (sales.First().Row.Symbol, sales.First().Row.Name,
                Proceeds: Hundredths(sales.Sum(sale => sale.Match.SaleProceedsUah)),
                Cost: Hundredths(sales.Sum(sale => sale.Match.PurchaseCostUah + sale.Match.ExpensesUah))))
            .OrderBy(asset => asset.Symbol, StringComparer.Ordinal).ToList();
        return new(year.Key, assets.Select(asset => new PeriodAsset(asset.Symbol, asset.Name, Amounts(asset.Proceeds, asset.Cost))).ToList(),
            Amounts(assets.Sum(asset => asset.Proceeds), assets.Sum(asset => asset.Cost)));
    }

    private static PeriodDividendYear ByAsset(IGrouping<int, PeriodDividend> year) => new(year.Key,
        year.GroupBy(row => row.Symbol).OrderBy(rows => rows.Key is null).ThenBy(rows => rows.Key, StringComparer.Ordinal)
            .Select(rows => new PeriodAssetDividends(rows.Key, rows.First().Name, Total(rows))).ToList(), Total(year));

    private static PeriodAssetAmounts Amounts(decimal proceeds, decimal cost) => new(Money(proceeds), Money(cost), Money(proceeds - cost));

    private static PeriodTaxYear Tax(int year, TaxSettingsRevision rates, IEnumerable<Sale> sales, IEnumerable<DividendPayment> payments, decimal? earlierLoss)
    {
        decimal result = Exact(sales.Sum(sale => sale.Match.ProfitUah)), taxable = result + (earlierLoss ?? 0m);
        var onSales = Tax(taxable, rates.InvestmentIncomePercent, rates.MilitaryPercent) with { IncomeUah = LedgerDecimal.Format(result) };
        var onDividends = Tax(Exact(payments.Sum(payment => Amount(payment.BeforeTaxUah!))), rates.DividendIncomePercent, rates.MilitaryPercent);
        return new(year, LedgerDecimal.Format(rates.InvestmentIncomePercent), LedgerDecimal.Format(rates.DividendIncomePercent),
            LedgerDecimal.Format(rates.MilitaryPercent), onSales, earlierLoss is null ? null : LedgerDecimal.Format(earlierLoss.Value),
            earlierLoss is null ? null : LedgerDecimal.Format(Math.Min(taxable, 0m)), onDividends, Money(Amount(onSales.TotalUah) + Amount(onDividends.TotalUah)));
    }

    private static PeriodTax Tax(decimal incomeUah, decimal taxPercent, decimal militaryPercent)
    {
        var amounts = ConfiguredTaxCalculator.Calculate(incomeUah, taxPercent, militaryPercent);
        return new(amounts.NetProfitUah, amounts.TaxBaseUah, amounts.InvestmentTaxUah, amounts.MilitaryTaxUah, amounts.TotalTaxUah);
    }

    private static PeriodPortfolio Details(Part part)
    {
        var (source, sales, payments) = part;
        var names = source.Dividends.Assets.Where(asset => asset.Symbol is not null).ToDictionary(asset => asset.Symbol!, asset => asset.Name);
        var dividends = payments.Select(payment => new PeriodDividend(payment.Date, payment.Symbol, payment.Symbol is null ? null : names[payment.Symbol],
            payment.BeforeTaxUsd, payment.RateToUah, payment.BeforeTaxUah!, payment.WithheldUsd)).ToList();
        return new(source.Ledger.Portfolio.Id, source.Ledger.Portfolio.Name, source.Ledger.Portfolio.IsArchived, source.Dividends.KnownFrom,
            source.Dividends.KnownThrough, Total(sales), Total(dividends), sales.Select(sale => sale.Row).ToList(), dividends);
    }

    private static PeriodSales Total(IEnumerable<Sale> sales) => Total(sales.Select(sale => sale.Match).ToList());

    private static PeriodSales Total(IReadOnlyList<RealizedTaxLotMatch> matches) => new(
        Sum(matches, item => item.PurchaseCostUsd), Sum(matches, item => item.PurchaseCostUah),
        Sum(matches, item => item.SaleProceedsUsd), Sum(matches, item => item.SaleProceedsUah),
        Sum(matches, item => item.ExpensesUsd), Sum(matches, item => item.ExpensesUah),
        Sum(matches, item => item.ProfitUsd), Sum(matches, item => item.ProfitUah));

    private static PeriodDividends Total(IEnumerable<PeriodDividend> dividends)
    {
        var list = dividends.ToList();
        return new(Sum(list, item => Amount(item.BeforeTaxUsd)), Sum(list, item => Amount(item.BeforeTaxUah)), Sum(list, item => Amount(item.WithheldUsd)));
    }

    private static string Sum<T>(IEnumerable<T> items, Func<T, decimal> amount) => LedgerDecimal.Format(Exact(items.Sum(amount)));

    // Sharing a fee between purchases leaves a remainder in the last of 28 digits. It must not move a tax across half a cent.
    private static decimal Exact(decimal value) => Math.Round(value, 10, MidpointRounding.AwayFromZero);

    private static decimal Hundredths(decimal value) => Math.Round(Exact(value), 2, MidpointRounding.AwayFromZero);

    private static decimal Amount(string text) => decimal.Parse(text, CultureInfo.InvariantCulture);

    private static string Money(decimal value) => value.ToString("0.00", CultureInfo.InvariantCulture);

    private sealed record Sale(DateOnly SoldOn, Guid InstrumentId, RealizedTaxLotMatch Match, PeriodSale Row);

    private sealed record Part(PeriodSource Source, List<Sale> Sales, List<DividendPayment> Payments);
}
