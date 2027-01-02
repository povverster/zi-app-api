using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

using ZiApp.Domain.MarketData;

namespace ZiApp.Infrastructure.Persistence.Configurations;

internal sealed class MarketPriceAnswerConfiguration : IEntityTypeConfiguration<MarketPriceAnswer>
{
    public void Configure(EntityTypeBuilder<MarketPriceAnswer> builder)
    {
        builder.ToTable("market_price_answers");
        builder.HasKey(x => x.Id);
        builder.Property(x => x.Id).HasColumnName("id").ValueGeneratedNever();
        builder.Property(x => x.Symbol).HasColumnName("symbol").HasMaxLength(40);
        builder.Property(x => x.AskedAtUtc).HasColumnName("asked_at_utc");
        builder.Property(x => x.FromDay).HasColumnName("from_day");
        builder.Property(x => x.Milliseconds).HasColumnName("milliseconds");
        builder.Property(x => x.HttpStatus).HasColumnName("http_status");
        builder.Property(x => x.Error).HasColumnName("error").HasConversion<string>().HasMaxLength(20);
        builder.Property(x => x.Days).HasColumnName("days");
        builder.HasIndex(x => x.AskedAtUtc).HasDatabaseName("ix_market_price_answers_time");
    }
}
