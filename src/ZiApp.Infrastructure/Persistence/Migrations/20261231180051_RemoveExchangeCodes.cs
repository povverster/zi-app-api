using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace ZiApp.Infrastructure.Persistence.Migrations;

/// <inheritdoc />
public partial class RemoveExchangeCodes : Migration
{
    /// <inheritdoc />
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        // A symbol now identifies one asset. Merging two of them needs a person's decision.
        migrationBuilder.Sql("""
            DO $$
            DECLARE shared text;
            BEGIN
                LOCK TABLE instruments, daily_closes IN ACCESS EXCLUSIVE MODE;
                SELECT string_agg(symbol, ', ' ORDER BY symbol) INTO shared
                FROM (SELECT symbol FROM instruments GROUP BY symbol HAVING count(*) > 1) repeated;
                IF shared IS NOT NULL THEN
                    RAISE EXCEPTION 'Several assets share one symbol: %. Give each its own symbol or delete the unused ones, then upgrade again.', shared;
                END IF;
            END $$;
            """);
        migrationBuilder.DropIndex(
            name: "ux_instruments_symbol_exchange_code",
            table: "instruments");

        migrationBuilder.DropIndex(
            name: "ix_daily_closes_alias",
            table: "daily_closes");

        migrationBuilder.DropIndex(
            name: "ux_daily_closes_revision",
            table: "daily_closes");

        migrationBuilder.DropColumn(
            name: "exchange_code",
            table: "instruments");

        migrationBuilder.DropColumn(
            name: "venue",
            table: "daily_closes");

        migrationBuilder.CreateIndex(
            name: "ux_instruments_symbol",
            table: "instruments",
            column: "symbol",
            unique: true);

        migrationBuilder.CreateIndex(
            name: "ix_daily_closes_alias",
            table: "daily_closes",
            columns: new[] { "source", "source_symbol", "session_date" });

        migrationBuilder.CreateIndex(
            name: "ux_daily_closes_revision",
            table: "daily_closes",
            columns: new[] { "series", "instrument_id", "source", "session_date", "revision" },
            unique: true)
            .Annotation("Npgsql:NullsDistinct", false);
    }

    /// <inheritdoc />
    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropIndex(
            name: "ux_instruments_symbol",
            table: "instruments");

        migrationBuilder.DropIndex(
            name: "ix_daily_closes_alias",
            table: "daily_closes");

        migrationBuilder.DropIndex(
            name: "ux_daily_closes_revision",
            table: "daily_closes");

        migrationBuilder.AddColumn<string>(
            name: "exchange_code",
            table: "instruments",
            type: "character varying(32)",
            maxLength: 32,
            nullable: false,
            defaultValue: "UNKNOWN");

        migrationBuilder.AddColumn<string>(
            name: "venue",
            table: "daily_closes",
            type: "character varying(32)",
            maxLength: 32,
            nullable: false,
            defaultValue: "UNKNOWN");

        // The removed codes cannot be restored. Each asset and its prices get the same placeholder.
        migrationBuilder.Sql("""
            UPDATE daily_closes SET venue = 'US' WHERE instrument_id IS NULL;
            ALTER TABLE instruments ALTER COLUMN exchange_code DROP DEFAULT;
            ALTER TABLE daily_closes ALTER COLUMN venue DROP DEFAULT;
            """);

        migrationBuilder.CreateIndex(
            name: "ux_instruments_symbol_exchange_code",
            table: "instruments",
            columns: new[] { "symbol", "exchange_code" },
            unique: true);

        migrationBuilder.CreateIndex(
            name: "ix_daily_closes_alias",
            table: "daily_closes",
            columns: new[] { "source", "source_symbol", "venue", "session_date" });

        migrationBuilder.CreateIndex(
            name: "ux_daily_closes_revision",
            table: "daily_closes",
            columns: new[] { "series", "instrument_id", "venue", "source", "session_date", "revision" },
            unique: true)
            .Annotation("Npgsql:NullsDistinct", false);
    }
}
