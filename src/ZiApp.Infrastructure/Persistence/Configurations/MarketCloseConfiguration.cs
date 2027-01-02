using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

using ZiApp.Domain.MarketData;

namespace ZiApp.Infrastructure.Persistence.Configurations;

internal sealed class MarketCloseConfiguration : IEntityTypeConfiguration<MarketClose>
{
    public void Configure(EntityTypeBuilder<MarketClose> builder)
    {
        builder.ToTable("market_closes", table =>
            table.HasCheckConstraint("ck_market_closes_value", "close_usd > 0 AND close_usd <> 'NaN'::numeric"));
        builder.HasKey(x => new { x.Symbol, x.Day });
        builder.Property(x => x.Symbol).HasColumnName("symbol").HasMaxLength(40);
        builder.Property(x => x.Day).HasColumnName("day");
        builder.Property(x => x.CloseUsd).HasColumnName("close_usd").HasPrecision(28, 12);
    }
}
