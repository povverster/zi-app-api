using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace ZiApp.Infrastructure.Persistence.Migrations;

/// <inheritdoc />
public partial class ImportCashOperations : Migration
{
    /// <inheritdoc />
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropCheckConstraint(
            name: "ck_portfolio_cash_movement_amount",
            table: "portfolio_cash_movements");

        migrationBuilder.DropCheckConstraint(
            name: "ck_portfolio_cash_movement_kind",
            table: "portfolio_cash_movements");

        migrationBuilder.AddColumn<string>(
            name: "broker_operation_ids",
            table: "portfolio_cash_movements",
            type: "character varying(1000)",
            maxLength: 1000,
            nullable: true);

        migrationBuilder.AddColumn<decimal>(
            name: "deducted_usd",
            table: "portfolio_cash_movements",
            type: "numeric(28,12)",
            precision: 28,
            scale: 12,
            nullable: false,
            defaultValue: 0m);

        migrationBuilder.AddCheckConstraint(
            name: "ck_portfolio_cash_movement_amount",
            table: "portfolio_cash_movements",
            sql: "line > 0 AND amount_usd <> 0 AND amount_usd <> 'NaN'::numeric AND (amount_usd > 0 OR kind = 'NetDividend')");

        migrationBuilder.AddCheckConstraint(
            name: "ck_portfolio_cash_movement_deducted",
            table: "portfolio_cash_movements",
            sql: "deducted_usd = 0 OR (deducted_usd <> 'NaN'::numeric AND (kind = 'NetDividend' OR (kind = 'Deposit' AND deducted_usd > 0)))");

        migrationBuilder.AddCheckConstraint(
            name: "ck_portfolio_cash_movement_kind",
            table: "portfolio_cash_movements",
            sql: "kind = 'NetDividend' OR (kind IN ('Deposit','Withdrawal','Fee') AND instrument_id IS NULL)");
    }

    /// <inheritdoc />
    protected override void Down(MigrationBuilder migrationBuilder)
    {
        // The older table has no place for these. Removing them would silently change the cash balance.
        migrationBuilder.Sql("""
            DO $$
            BEGIN
                LOCK TABLE portfolio_cash_movements IN ACCESS EXCLUSIVE MODE;
                IF EXISTS (SELECT 1 FROM portfolio_cash_movements
                           WHERE broker_operation_ids IS NOT NULL OR deducted_usd <> 0 OR kind = 'Fee') THEN
                    RAISE EXCEPTION 'Downgrade would erase imported cash operations. Use a forward migration.';
                END IF;
            END $$;
            """);
        migrationBuilder.DropCheckConstraint(
            name: "ck_portfolio_cash_movement_amount",
            table: "portfolio_cash_movements");

        migrationBuilder.DropCheckConstraint(
            name: "ck_portfolio_cash_movement_deducted",
            table: "portfolio_cash_movements");

        migrationBuilder.DropCheckConstraint(
            name: "ck_portfolio_cash_movement_kind",
            table: "portfolio_cash_movements");

        migrationBuilder.DropColumn(
            name: "broker_operation_ids",
            table: "portfolio_cash_movements");

        migrationBuilder.DropColumn(
            name: "deducted_usd",
            table: "portfolio_cash_movements");

        migrationBuilder.AddCheckConstraint(
            name: "ck_portfolio_cash_movement_amount",
            table: "portfolio_cash_movements",
            sql: "line > 0 AND amount_usd > 0 AND amount_usd <> 'NaN'::numeric");

        migrationBuilder.AddCheckConstraint(
            name: "ck_portfolio_cash_movement_kind",
            table: "portfolio_cash_movements",
            sql: "kind = 'NetDividend' OR (kind IN ('Deposit','Withdrawal') AND instrument_id IS NULL)");
    }
}
