using ZiApp.Application.Ledger;
using ZiApp.Application.Trading;
using ZiApp.Domain.TaxReports;

namespace ZiApp.Application.Reports;

public sealed record SaveTaxSettingsInput(string InvestmentIncomePercent, string MilitaryPercent, string DividendIncomePercent)
{
    public bool IsValid() => IsRate(InvestmentIncomePercent) && IsRate(MilitaryPercent) && IsRate(DividendIncomePercent);

    private static bool IsRate(string? text) =>
        TradingValidation.TryAmount(text, true, out decimal value) && value <= 100m
        && (!text!.Contains('.', StringComparison.Ordinal) || text.Length - text.IndexOf('.', StringComparison.Ordinal) - 1 <= 4);
}

public sealed record TaxSettingsDetails(Guid Id, int TaxYear, string InvestmentIncomePercent, string MilitaryPercent,
    string DividendIncomePercent, DateTimeOffset CreatedAtUtc)
{
    public static TaxSettingsDetails From(TaxSettingsRevision value) => new(value.Id, value.TaxYear,
        LedgerDecimal.Format(value.InvestmentIncomePercent), LedgerDecimal.Format(value.MilitaryPercent),
        LedgerDecimal.Format(value.DividendIncomePercent), value.CreatedAtUtc);
}

public interface ITaxSettingsRepository
{
    Task<TaxSettingsDetails> SaveAsync(Guid owner, int year, SaveTaxSettingsInput input, CancellationToken cancellationToken);
    Task<TaxSettingsDetails?> LatestAsync(Guid owner, int year, CancellationToken cancellationToken);
    Task<TradingPage<TaxSettingsDetails>> HistoryAsync(Guid owner, int year, int page, int pageSize, CancellationToken cancellationToken);
}
