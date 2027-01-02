using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

using ZiApp.Domain.TaxReports;

namespace ZiApp.Infrastructure.Persistence.Configurations;

public sealed class TaxSettingsRevisionConfiguration : IEntityTypeConfiguration<TaxSettingsRevision>
{
    public void Configure(EntityTypeBuilder<TaxSettingsRevision> builder)
    {
        ArgumentNullException.ThrowIfNull(builder);
        builder.ToTable("tax_settings_revisions", table =>
        {
            table.HasCheckConstraint("ck_tax_settings_year", "tax_year BETWEEN 2000 AND 9998");
            table.HasCheckConstraint("ck_tax_settings_rates", "investment_income_percent BETWEEN 0 AND 100 AND military_percent BETWEEN 0 AND 100 AND dividend_income_percent BETWEEN 0 AND 100");
        });
        builder.HasKey(r => r.Id);
        builder.Property(r => r.Id).HasColumnName("id").ValueGeneratedNever();
        builder.Property(r => r.OwnerAccountId).HasColumnName("owner_account_id");
        builder.Property(r => r.TaxYear).HasColumnName("tax_year");
        builder.Property(r => r.InvestmentIncomePercent).HasColumnName("investment_income_percent").HasPrecision(7, 4);
        builder.Property(r => r.MilitaryPercent).HasColumnName("military_percent").HasPrecision(7, 4);
        builder.Property(r => r.DividendIncomePercent).HasColumnName("dividend_income_percent").HasPrecision(7, 4);
        builder.Property(r => r.CreatedAtUtc).HasColumnName("created_at_utc");
        builder.HasOne(r => r.OwnerAccount).WithMany().HasForeignKey(r => r.OwnerAccountId).OnDelete(DeleteBehavior.Restrict);
        builder.HasIndex(r => new { r.OwnerAccountId, r.TaxYear, r.CreatedAtUtc, r.Id });
    }
}
