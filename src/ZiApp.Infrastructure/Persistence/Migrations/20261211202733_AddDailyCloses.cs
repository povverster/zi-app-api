using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace ZiApp.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class AddDailyCloses : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "daily_closes",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    series = table.Column<string>(type: "character varying(32)", maxLength: 32, nullable: false),
                    instrument_id = table.Column<Guid>(type: "uuid", nullable: true),
                    venue = table.Column<string>(type: "character varying(32)", maxLength: 32, nullable: false),
                    currency = table.Column<string>(type: "character varying(3)", maxLength: 3, nullable: false),
                    source = table.Column<string>(type: "character varying(100)", maxLength: 100, nullable: false),
                    source_symbol = table.Column<string>(type: "character varying(100)", maxLength: 100, nullable: false),
                    session_date = table.Column<DateOnly>(type: "date", nullable: false),
                    closed_at_utc = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    revision = table.Column<int>(type: "integer", nullable: false),
                    level = table.Column<decimal>(type: "numeric(28,12)", precision: 28, scale: 12, nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_daily_closes", x => x.id);
                    table.CheckConstraint("ck_daily_closes_series", "(series = 'RawSecurity' AND instrument_id IS NOT NULL) OR (series IN ('Sp500GrossTotalReturn', 'Sp500Price') AND instrument_id IS NULL)");
                    table.CheckConstraint("ck_daily_closes_session", "(closed_at_utc AT TIME ZONE 'UTC')::date = session_date");
                    table.CheckConstraint("ck_daily_closes_value", "currency = 'USD' AND revision > 0 AND level <> 'NaN'::numeric AND (level > 0 OR (series = 'RawSecurity' AND level = 0))");
                    table.ForeignKey(
                        name: "FK_daily_closes_instruments_instrument_id",
                        column: x => x.instrument_id,
                        principalTable: "instruments",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateIndex(
                name: "IX_daily_closes_instrument_id",
                table: "daily_closes",
                column: "instrument_id");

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

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.Sql("""
                DO $$
                BEGIN
                    LOCK TABLE daily_closes IN ACCESS EXCLUSIVE MODE;
                    IF EXISTS (SELECT 1 FROM daily_closes) THEN
                        RAISE EXCEPTION 'Downgrade would erase daily close history. Use a forward migration.';
                    END IF;
                END $$;
                """);
            migrationBuilder.DropTable(
                name: "daily_closes");
        }
    }
}
