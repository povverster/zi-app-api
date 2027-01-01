using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

using ZiApp.Domain.Portfolios;

namespace ZiApp.Infrastructure.Persistence.Configurations;

public sealed class PortfolioBalanceConfiguration : IEntityTypeConfiguration<PortfolioBalance>
{
    public void Configure(EntityTypeBuilder<PortfolioBalance> builder)
    {
        ArgumentNullException.ThrowIfNull(builder);
        builder.ToTable("portfolio_balances", t => t.HasCheckConstraint("ck_portfolio_balance_values",
            "balance_usd >= 0 AND balance_usd <> 'NaN'::numeric AND index_level >= 1 AND index_level <> 'NaN'::numeric"));
        builder.HasKey(x => new { x.PortfolioId, x.Date });
        builder.Property(x => x.PortfolioId).HasColumnName("portfolio_id");
        builder.Property(x => x.Date).HasColumnName("date");
        builder.Property(x => x.BalanceUsd).HasColumnName("balance_usd").HasPrecision(15, 2);
        builder.Property(x => x.IndexLevel).HasColumnName("index_level").HasPrecision(11, 4);
        builder.HasOne<Portfolio>().WithMany().HasForeignKey(x => x.PortfolioId).OnDelete(DeleteBehavior.Restrict);
    }
}