using ZiApp.Application.Security;

namespace ZiApp.Application.Reports;

public sealed class PeriodTaxReportService(ICurrentAccount account, IPeriodTaxRepository repository, TimeProvider clock)
{
    /// <param name="portfolioId">Null for all portfolios, also archived ones.</param>
    /// <param name="from">The first broker calendar date.</param>
    /// <param name="to">The last one. It can be later than today, up to the end of this year.</param>
    public async Task<ReportResult<PeriodTaxResult>> GetAsync(Guid? portfolioId, DateOnly from, DateOnly to, CancellationToken cancellationToken)
    {
        if (await account.GetActiveAccountIdAsync(cancellationToken) is not { } owner) { return new(null, ReportError.AccountUnavailable); }
        var now = clock.GetUtcNow();
        if (from.Year < 2000 || from > to || to.Year > now.Year) { return new(null, ReportError.InvalidInput); }
        try
        {
            var sources = await repository.LoadAsync(owner, portfolioId, now, cancellationToken);
            return sources is null ? new(null, ReportError.NotFound) : new(PeriodTaxReportBuilder.Build(sources, from, to, now));
        }
        catch (ReportValidationException error) { return new(null, error.Error); }
        catch (Exception error) when (error is OverflowException or ArgumentException or InvalidOperationException)
        { return new(null, ReportError.InvalidLedger); }
    }
}
