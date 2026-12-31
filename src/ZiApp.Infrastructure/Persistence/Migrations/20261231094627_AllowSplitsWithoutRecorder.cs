using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace ZiApp.Infrastructure.Persistence.Migrations;

/// <inheritdoc />
public partial class AllowSplitsWithoutRecorder : Migration
{
    /// <inheritdoc />
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropCheckConstraint(
            name: "ck_stock_splits_correction",
            table: "stock_splits");

        migrationBuilder.DropCheckConstraint(
            name: "ck_stock_splits_provenance",
            table: "stock_splits");

        migrationBuilder.AddCheckConstraint(
            name: "ck_stock_splits_correction",
            table: "stock_splits",
            sql: "(previous_split_id IS NULL AND correction_reason IS NULL) OR (previous_split_id IS NOT NULL AND previous_split_id <> id AND correction_reason IS NOT NULL AND recorded_at_utc IS NOT NULL)");

        migrationBuilder.AddCheckConstraint(
            name: "ck_stock_splits_provenance",
            table: "stock_splits",
            sql: "(recorded_by_account_id IS NULL AND recorded_at_utc IS NULL AND effective_at_original IS NULL AND source_reference IS NULL) OR (recorded_at_utc IS NOT NULL AND effective_at_original IS NOT NULL AND source_reference IS NOT NULL)");
    }

    /// <inheritdoc />
    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.Sql("""
            DO $$
            BEGIN
                LOCK TABLE stock_splits IN ACCESS EXCLUSIVE MODE;
                IF EXISTS (SELECT 1 FROM stock_splits WHERE recorded_at_utc IS NOT NULL AND recorded_by_account_id IS NULL) THEN
                    RAISE EXCEPTION 'Cannot downgrade while splits recorded by deleted accounts exist. Use a forward migration.';
                END IF;
            END $$;
            """);
        migrationBuilder.DropCheckConstraint(
            name: "ck_stock_splits_correction",
            table: "stock_splits");

        migrationBuilder.DropCheckConstraint(
            name: "ck_stock_splits_provenance",
            table: "stock_splits");

        migrationBuilder.AddCheckConstraint(
            name: "ck_stock_splits_correction",
            table: "stock_splits",
            sql: "(previous_split_id IS NULL AND correction_reason IS NULL) OR (previous_split_id IS NOT NULL AND previous_split_id <> id AND correction_reason IS NOT NULL AND recorded_by_account_id IS NOT NULL)");

        migrationBuilder.AddCheckConstraint(
            name: "ck_stock_splits_provenance",
            table: "stock_splits",
            sql: "(recorded_by_account_id IS NULL AND recorded_at_utc IS NULL AND effective_at_original IS NULL AND source_reference IS NULL) OR (recorded_by_account_id IS NOT NULL AND recorded_at_utc IS NOT NULL AND effective_at_original IS NOT NULL AND source_reference IS NOT NULL)");
    }
}
