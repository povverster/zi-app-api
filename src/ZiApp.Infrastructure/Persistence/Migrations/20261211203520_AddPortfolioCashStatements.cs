using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace ZiApp.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class AddPortfolioCashStatements : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "portfolio_cash_statements",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    portfolio_id = table.Column<Guid>(type: "uuid", nullable: false),
                    revision = table.Column<int>(type: "integer", nullable: false),
                    opening_at_utc = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    opening_usd = table.Column<decimal>(type: "numeric(28,12)", precision: 28, scale: 12, nullable: false),
                    flows_confirmed_through_utc = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    dividends_confirmed_through_utc = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_portfolio_cash_statements", x => x.id);
                    table.CheckConstraint("ck_portfolio_cash_coverage", "flows_confirmed_through_utc >= opening_at_utc AND dividends_confirmed_through_utc >= opening_at_utc");
                    table.CheckConstraint("ck_portfolio_cash_opening", "revision > 0 AND opening_usd >= 0 AND opening_usd <> 'NaN'::numeric");
                    table.ForeignKey(
                        name: "FK_portfolio_cash_statements_portfolios_portfolio_id",
                        column: x => x.portfolio_id,
                        principalTable: "portfolios",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "portfolio_cash_movements",
                columns: table => new
                {
                    statement_id = table.Column<Guid>(type: "uuid", nullable: false),
                    line = table.Column<int>(type: "integer", nullable: false),
                    kind = table.Column<string>(type: "character varying(16)", maxLength: 16, nullable: false),
                    amount_usd = table.Column<decimal>(type: "numeric(28,12)", precision: 28, scale: 12, nullable: false),
                    effective_at_original = table.Column<string>(type: "character varying(32)", maxLength: 32, nullable: false),
                    effective_at_utc = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    instrument_id = table.Column<Guid>(type: "uuid", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_portfolio_cash_movements", x => new { x.statement_id, x.line });
                    table.CheckConstraint("ck_portfolio_cash_movement_amount", "line > 0 AND amount_usd > 0 AND amount_usd <> 'NaN'::numeric");
                    table.CheckConstraint("ck_portfolio_cash_movement_kind", "kind = 'NetDividend' OR (kind IN ('Deposit','Withdrawal') AND instrument_id IS NULL)");
                    table.ForeignKey(
                        name: "FK_portfolio_cash_movements_instruments_instrument_id",
                        column: x => x.instrument_id,
                        principalTable: "instruments",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_portfolio_cash_movements_portfolio_cash_statements_statemen~",
                        column: x => x.statement_id,
                        principalTable: "portfolio_cash_statements",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateIndex(
                name: "IX_portfolio_cash_movements_instrument_id",
                table: "portfolio_cash_movements",
                column: "instrument_id");

            migrationBuilder.CreateIndex(
                name: "IX_portfolio_cash_statements_portfolio_id_revision",
                table: "portfolio_cash_statements",
                columns: new[] { "portfolio_id", "revision" },
                unique: true);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.Sql("""
                DO $$
                BEGIN
                    LOCK TABLE portfolio_cash_statements, portfolio_cash_movements IN ACCESS EXCLUSIVE MODE;
                    IF EXISTS (SELECT 1 FROM portfolio_cash_statements) THEN
                        RAISE EXCEPTION 'Downgrade would erase portfolio cash history. Use a forward migration.';
                    END IF;
                END $$;
                """);
            migrationBuilder.DropTable(
                name: "portfolio_cash_movements");

            migrationBuilder.DropTable(
                name: "portfolio_cash_statements");
        }
    }
}
