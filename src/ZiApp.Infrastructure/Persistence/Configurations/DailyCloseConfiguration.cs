using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

using ZiApp.Domain.Instruments;
using ZiApp.Domain.MarketData;

namespace ZiApp.Infrastructure.Persistence.Configurations;

public sealed class DailyCloseConfiguration : IEntityTypeConfiguration<DailyClose>
{
    public void Configure(EntityTypeBuilder<DailyClose> builder)
    {
        ArgumentNullException.ThrowIfNull(builder);
        builder.ToTable("daily_closes", table =>
        {
            table.HasCheckConstraint("ck_daily_closes_series",
                "(series = 'RawSecurity' AND instrument_id IS NOT NULL) OR (series IN ('Sp500GrossTotalReturn', 'Sp500Price') AND instrument_id IS NULL)");
            table.HasCheckConstraint("ck_daily_closes_value",
                "currency = 'USD' AND revision > 0 AND level <> 'NaN'::numeric AND (level > 0 OR (series = 'RawSecurity' AND level = 0))");
            table.HasCheckConstraint("ck_daily_closes_session", "(closed_at_utc AT TIME ZONE 'UTC')::date = session_date");
        });
        builder.HasKey(x => x.Id);
        builder.Property(x => x.Id).HasColumnName("id").ValueGeneratedNever();
        builder.Property(x => x.Series).HasColumnName("series").HasConversion<string>().HasMaxLength(32);
        builder.Property(x => x.InstrumentId).HasColumnName("instrument_id");
        builder.HasOne<Instrument>().WithMany().HasForeignKey(x => x.InstrumentId).OnDelete(DeleteBehavior.Restrict);
        builder.Property(x => x.Venue).HasColumnName("venue").HasMaxLength(32);
        builder.Property(x => x.Currency).HasColumnName("currency").HasMaxLength(3);
        builder.Property(x => x.Source).HasColumnName("source").HasMaxLength(100);
        builder.Property(x => x.SourceSymbol).HasColumnName("source_symbol").HasMaxLength(100);
        builder.Property(x => x.SessionDate).HasColumnName("session_date");
        builder.Property(x => x.ClosedAtUtc).HasColumnName("closed_at_utc");
        builder.Property(x => x.Revision).HasColumnName("revision");
        builder.Property(x => x.Level).HasColumnName("level").HasPrecision(28, 12);
        builder.HasIndex(x => new { x.Source, x.SourceSymbol, x.Venue, x.SessionDate })
            .HasDatabaseName("ix_daily_closes_alias");
        builder.HasIndex(x => new { x.Series, x.InstrumentId, x.Venue, x.Source, x.SessionDate, x.Revision })
            .HasDatabaseName("ux_daily_closes_revision").IsUnique().AreNullsDistinct(false);
    }
}
