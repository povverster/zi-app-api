using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

using ZiApp.Application.Portfolios;
using ZiApp.Domain.Instruments;
using ZiApp.Domain.Portfolios;

namespace ZiApp.Infrastructure.Persistence.Configurations;

public sealed class PortfolioCashConfiguration : IEntityTypeConfiguration<PortfolioCashStatement>,
    IEntityTypeConfiguration<PortfolioCashMovement>
{
    public void Configure(EntityTypeBuilder<PortfolioCashStatement> builder)
    {
        ArgumentNullException.ThrowIfNull(builder);
        builder.ToTable("portfolio_cash_statements", t =>
        {
            t.HasCheckConstraint("ck_portfolio_cash_opening", "revision > 0 AND opening_usd >= 0 AND opening_usd <> 'NaN'::numeric");
            t.HasCheckConstraint("ck_portfolio_cash_coverage",
                "flows_confirmed_through_utc >= opening_at_utc AND dividends_confirmed_through_utc >= opening_at_utc");
        });
        builder.HasKey(x => x.Id);
        builder.Property(x => x.Id).HasColumnName("id").ValueGeneratedNever();
        builder.Property(x => x.PortfolioId).HasColumnName("portfolio_id");
        builder.Property(x => x.Revision).HasColumnName("revision");
        builder.Property(x => x.OpeningAtUtc).HasColumnName("opening_at_utc");
        builder.Property(x => x.OpeningUsd).HasColumnName("opening_usd").HasPrecision(28, 12);
        builder.Property(x => x.FlowsConfirmedThroughUtc).HasColumnName("flows_confirmed_through_utc");
        builder.Property(x => x.DividendsConfirmedThroughUtc).HasColumnName("dividends_confirmed_through_utc");
        builder.HasIndex(x => new { x.PortfolioId, x.Revision }).IsUnique();
        builder.HasOne<Portfolio>().WithMany().HasForeignKey(x => x.PortfolioId).OnDelete(DeleteBehavior.Restrict);
        builder.HasMany(x => x.Movements).WithOne().HasForeignKey(x => x.StatementId).OnDelete(DeleteBehavior.Restrict);
    }

    public void Configure(EntityTypeBuilder<PortfolioCashMovement> builder)
    {
        ArgumentNullException.ThrowIfNull(builder);
        builder.ToTable("portfolio_cash_movements", t =>
        {
            t.HasCheckConstraint("ck_portfolio_cash_movement_amount",
                "line > 0 AND amount_usd <> 0 AND amount_usd <> 'NaN'::numeric AND (amount_usd > 0 OR kind = 'NetDividend')");
            t.HasCheckConstraint("ck_portfolio_cash_movement_deducted",
                "deducted_usd = 0 OR (deducted_usd <> 'NaN'::numeric AND (kind = 'NetDividend' OR (kind = 'Deposit' AND deducted_usd > 0)))");
            t.HasCheckConstraint("ck_portfolio_cash_movement_kind",
                "kind = 'NetDividend' OR (kind IN ('Deposit','Withdrawal','Fee') AND instrument_id IS NULL)");
        });
        builder.HasKey(x => new { x.StatementId, x.Line });
        builder.Property(x => x.StatementId).HasColumnName("statement_id");
        builder.Property(x => x.Line).HasColumnName("line");
        builder.Property(x => x.Kind).HasColumnName("kind").HasConversion<string>().HasMaxLength(16);
        builder.Property(x => x.AmountUsd).HasColumnName("amount_usd").HasPrecision(28, 12);
        builder.Property(x => x.EffectiveAtOriginal).HasColumnName("effective_at_original").HasMaxLength(32);
        builder.Property(x => x.EffectiveAtUtc).HasColumnName("effective_at_utc");
        builder.Property(x => x.InstrumentId).HasColumnName("instrument_id");
        builder.Property(x => x.DeductedUsd).HasColumnName("deducted_usd").HasPrecision(28, 12).HasDefaultValue(0m);
        builder.Property(x => x.BrokerOperationIds).HasColumnName("broker_operation_ids")
            .HasMaxLength(CashStatementBuilder.MaximumOperationIds);
        builder.HasOne<Instrument>().WithMany().HasForeignKey(x => x.InstrumentId).OnDelete(DeleteBehavior.Restrict);
    }
}
