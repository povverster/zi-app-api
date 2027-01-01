using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace ZiApp.Infrastructure.Persistence.Migrations;

/// <inheritdoc />
public partial class AddPortfolioBalances : Migration
{
    /// <inheritdoc />
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.CreateTable(
            name: "portfolio_balances",
            columns: table => new
            {
                portfolio_id = table.Column<Guid>(type: "uuid", nullable: false),
                date = table.Column<DateOnly>(type: "date", nullable: false),
                balance_usd = table.Column<decimal>(type: "numeric(15,2)", precision: 15, scale: 2, nullable: false),
                index_level = table.Column<decimal>(type: "numeric(11,4)", precision: 11, scale: 4, nullable: false)
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_portfolio_balances", x => new { x.portfolio_id, x.date });
                table.CheckConstraint("ck_portfolio_balance_values", "balance_usd >= 0 AND balance_usd <> 'NaN'::numeric AND index_level >= 1 AND index_level <> 'NaN'::numeric");
                table.ForeignKey(
                    name: "FK_portfolio_balances_portfolios_portfolio_id",
                    column: x => x.portfolio_id,
                    principalTable: "portfolios",
                    principalColumn: "id",
                    onDelete: ReferentialAction.Restrict);
            });
    }

    /// <inheritdoc />
    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.Sql("""
            DO $$
            BEGIN
                LOCK TABLE portfolio_balances IN ACCESS EXCLUSIVE MODE;
                IF EXISTS (SELECT 1 FROM portfolio_balances) THEN
                    RAISE EXCEPTION 'Downgrade would erase recorded balances. Use a forward migration.';
                END IF;
            END $$;
            """);
        migrationBuilder.DropTable(
            name: "portfolio_balances");
    }
}
