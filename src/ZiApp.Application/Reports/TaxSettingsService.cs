using ZiApp.Application.Security;
using ZiApp.Application.Trading;

namespace ZiApp.Application.Reports;

public sealed class TaxSettingsService(ICurrentAccount account, ITaxSettingsRepository repository, TimeProvider clock)
{
    public async Task<ReportResult<TaxSettingsDetails>> SaveAsync(int year, SaveTaxSettingsInput input, CancellationToken ct)
    {
        Guid? owner = await account.GetActiveAccountIdAsync(ct);
        if (owner is null) { return new(null, ReportError.AccountUnavailable); }
        if (!ValidYear(year) || input is null || !input.IsValid()) { return new(null, ReportError.InvalidInput); }
        return new(await repository.SaveAsync(owner.Value, year, input, ct));
    }

    public async Task<ReportResult<TaxSettingsDetails>> LatestAsync(int year, CancellationToken ct)
    {
        Guid? owner = await account.GetActiveAccountIdAsync(ct);
        if (owner is null) { return new(null, ReportError.AccountUnavailable); }
        if (!ValidYear(year)) { return new(null, ReportError.InvalidInput); }
        var result = await repository.LatestAsync(owner.Value, year, ct);
        return result is null ? new(null, ReportError.NotFound) : new(result);
    }

    public async Task<ReportResult<TradingPage<TaxSettingsDetails>>> HistoryAsync(int year, int page, int pageSize, CancellationToken ct)
    {
        Guid? owner = await account.GetActiveAccountIdAsync(ct);
        if (owner is null) { return new(null, ReportError.AccountUnavailable); }
        if (!ValidYear(year) || !TradingValidation.IsPageValid(page, pageSize)) { return new(null, ReportError.InvalidInput); }
        return new(await repository.HistoryAsync(owner.Value, year, page, pageSize, ct));
    }

    private bool ValidYear(int year) => year >= 2000 && year <= Math.Min(clock.GetUtcNow().Year, 9998);
}
