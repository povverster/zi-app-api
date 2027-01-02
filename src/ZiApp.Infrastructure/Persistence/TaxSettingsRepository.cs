using System.Globalization;

using Microsoft.EntityFrameworkCore;

using ZiApp.Application.Reports;
using ZiApp.Application.Trading;
using ZiApp.Domain.TaxReports;

namespace ZiApp.Infrastructure.Persistence;

public sealed class TaxSettingsRepository(ApplicationDbContext db, TimeProvider clock) : ITaxSettingsRepository
{
    public async Task<TaxSettingsDetails> SaveAsync(Guid owner, int year, SaveTaxSettingsInput input, CancellationToken cancellationToken)
    {
        var revision = new TaxSettingsRevision(Guid.CreateVersion7(), owner, year,
            decimal.Parse(input.InvestmentIncomePercent, CultureInfo.InvariantCulture),
            decimal.Parse(input.MilitaryPercent, CultureInfo.InvariantCulture),
            decimal.Parse(input.DividendIncomePercent, CultureInfo.InvariantCulture), CapturedNow());
        db.TaxSettingsRevisions.Add(revision);
        await db.SaveChangesAsync(cancellationToken);
        return TaxSettingsDetails.From(revision);
    }

    public async Task<TaxSettingsDetails?> LatestAsync(Guid owner, int year, CancellationToken cancellationToken)
    {
        var revision = await SettingsQuery(owner, year).FirstOrDefaultAsync(cancellationToken);
        return revision is null ? null : TaxSettingsDetails.From(revision);
    }

    public async Task<TradingPage<TaxSettingsDetails>> HistoryAsync(Guid owner, int year, int page, int pageSize, CancellationToken cancellationToken)
    {
        var query = SettingsQuery(owner, year);
        int count = await query.CountAsync(cancellationToken);
        var items = await query.Skip((page - 1) * pageSize).Take(pageSize).ToListAsync(cancellationToken);
        return new(items.Select(TaxSettingsDetails.From).ToList(), page, pageSize, count);
    }

    private IOrderedQueryable<TaxSettingsRevision> SettingsQuery(Guid owner, int year) =>
        db.TaxSettingsRevisions.AsNoTracking().Where(s => s.OwnerAccountId == owner && s.TaxYear == year)
            .OrderByDescending(s => s.CreatedAtUtc).ThenByDescending(s => s.Id);

    private DateTimeOffset CapturedNow()
    {
        DateTimeOffset now = clock.GetUtcNow();
        return new(now.UtcTicks - now.UtcTicks % 10, TimeSpan.Zero);
    }
}
