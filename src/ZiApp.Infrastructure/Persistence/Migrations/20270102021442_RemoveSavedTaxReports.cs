using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace ZiApp.Infrastructure.Persistence.Migrations;

/// <inheritdoc />
public partial class RemoveSavedTaxReports : Migration
{
    /// <summary>Deletes the saved drafts, configured reports and annual summaries. The tax report of today stores nothing. Tax settings stay.</summary>
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropTable(
            name: "annual_preparation_drafts");

        migrationBuilder.DropTable(
            name: "configured_tax_reports");

        migrationBuilder.DropTable(
            name: "tax_lot_match_snapshots");

        migrationBuilder.DropTable(
            name: "tax_calculation_runs");
    }

    /// <summary>Creates the tables again, but the deleted reports do not come back.</summary>
    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.CreateTable(
            name: "annual_preparation_drafts",
            columns: table => new
            {
                id = table.Column<Guid>(type: "uuid", nullable: false),
                owner_account_id = table.Column<Guid>(type: "uuid", nullable: false),
                created_at_utc = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                schema_version = table.Column<string>(type: "character varying(100)", maxLength: 100, nullable: false),
                snapshot_json = table.Column<string>(type: "text", nullable: false),
                snapshot_sha256 = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: false),
                tax_year = table.Column<int>(type: "integer", nullable: false)
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_annual_preparation_drafts", x => x.id);
                table.CheckConstraint("ck_annual_preparation_hash", "snapshot_sha256 ~ '^[0-9A-F]{64}$'");
                table.CheckConstraint("ck_annual_preparation_year", "tax_year BETWEEN 2000 AND 9998");
                table.ForeignKey(
                    name: "FK_annual_preparation_drafts_user_accounts_owner_account_id",
                    column: x => x.owner_account_id,
                    principalTable: "user_accounts",
                    principalColumn: "id",
                    onDelete: ReferentialAction.Restrict);
            });

        migrationBuilder.CreateTable(
            name: "tax_calculation_runs",
            columns: table => new
            {
                id = table.Column<Guid>(type: "uuid", nullable: false),
                portfolio_id = table.Column<Guid>(type: "uuid", nullable: false),
                calculation_version = table.Column<string>(type: "character varying(100)", maxLength: 100, nullable: false),
                created_at_utc = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                input_sha256 = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: true),
                report_schema_version = table.Column<string>(type: "character varying(100)", maxLength: 100, nullable: true),
                snapshot_json = table.Column<string>(type: "text", nullable: true),
                snapshot_sha256 = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: true),
                tax_year = table.Column<int>(type: "integer", nullable: false)
            },
            constraints: table =>
            {
                table.PrimaryKey("pk_tax_calculation_runs", x => x.id);
                table.CheckConstraint("ck_tax_calculation_runs_snapshot", "(report_schema_version IS NULL AND input_sha256 IS NULL AND snapshot_sha256 IS NULL AND snapshot_json IS NULL) OR (report_schema_version IS NOT NULL AND input_sha256 IS NOT NULL AND snapshot_sha256 IS NOT NULL AND snapshot_json IS NOT NULL AND input_sha256 ~ '^[0-9A-F]{64}$' AND snapshot_sha256 ~ '^[0-9A-F]{64}$')");
                table.CheckConstraint("ck_tax_calculation_runs_tax_year", "tax_year BETWEEN 2000 AND 9999");
                table.ForeignKey(
                    name: "fk_tax_calculation_runs_portfolios_portfolio_id",
                    column: x => x.portfolio_id,
                    principalTable: "portfolios",
                    principalColumn: "id",
                    onDelete: ReferentialAction.Restrict);
            });

        migrationBuilder.CreateTable(
            name: "configured_tax_reports",
            columns: table => new
            {
                id = table.Column<Guid>(type: "uuid", nullable: false),
                settings_id = table.Column<Guid>(type: "uuid", nullable: false),
                source_report_id = table.Column<Guid>(type: "uuid", nullable: false),
                created_at_utc = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                schema_version = table.Column<string>(type: "character varying(100)", maxLength: 100, nullable: false),
                snapshot_json = table.Column<string>(type: "text", nullable: false),
                snapshot_sha256 = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: false),
                tax_year = table.Column<int>(type: "integer", nullable: false)
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_configured_tax_reports", x => x.id);
                table.CheckConstraint("ck_configured_tax_hash", "snapshot_sha256 ~ '^[0-9A-F]{64}$'");
                table.CheckConstraint("ck_configured_tax_year", "tax_year BETWEEN 2000 AND 9998");
                table.ForeignKey(
                    name: "FK_configured_tax_reports_tax_calculation_runs_source_report_id",
                    column: x => x.source_report_id,
                    principalTable: "tax_calculation_runs",
                    principalColumn: "id",
                    onDelete: ReferentialAction.Restrict);
                table.ForeignKey(
                    name: "FK_configured_tax_reports_tax_settings_revisions_settings_id",
                    column: x => x.settings_id,
                    principalTable: "tax_settings_revisions",
                    principalColumn: "id",
                    onDelete: ReferentialAction.Restrict);
            });

        migrationBuilder.CreateTable(
            name: "tax_lot_match_snapshots",
            columns: table => new
            {
                id = table.Column<Guid>(type: "uuid", nullable: false),
                purchase_transaction_id = table.Column<Guid>(type: "uuid", nullable: false),
                sale_transaction_id = table.Column<Guid>(type: "uuid", nullable: false),
                tax_calculation_run_id = table.Column<Guid>(type: "uuid", nullable: false),
                expenses_uah = table.Column<decimal>(type: "numeric", nullable: false),
                expenses_usd = table.Column<decimal>(type: "numeric", nullable: false),
                gross_difference_uah = table.Column<decimal>(type: "numeric", nullable: false),
                gross_difference_usd = table.Column<decimal>(type: "numeric", nullable: false),
                matched_quantity = table.Column<decimal>(type: "numeric", nullable: false),
                profit_uah = table.Column<decimal>(type: "numeric", nullable: false),
                profit_usd = table.Column<decimal>(type: "numeric", nullable: false),
                purchase_cost_uah = table.Column<decimal>(type: "numeric", nullable: false),
                purchase_cost_usd = table.Column<decimal>(type: "numeric", nullable: false),
                purchase_fee_uah = table.Column<decimal>(type: "numeric", nullable: false),
                purchase_fee_usd = table.Column<decimal>(type: "numeric", nullable: false),
                sale_fee_uah = table.Column<decimal>(type: "numeric", nullable: false),
                sale_fee_usd = table.Column<decimal>(type: "numeric", nullable: false),
                sale_proceeds_uah = table.Column<decimal>(type: "numeric", nullable: false),
                sale_proceeds_usd = table.Column<decimal>(type: "numeric", nullable: false)
            },
            constraints: table =>
            {
                table.PrimaryKey("pk_tax_lot_match_snapshots", x => x.id);
                table.CheckConstraint("ck_tax_lot_match_snapshots_quantity", "matched_quantity > 0");
                table.ForeignKey(
                    name: "fk_tax_lot_matches_tax_calculation_runs_run_id",
                    column: x => x.tax_calculation_run_id,
                    principalTable: "tax_calculation_runs",
                    principalColumn: "id",
                    onDelete: ReferentialAction.Cascade);
                table.ForeignKey(
                    name: "fk_tax_lot_matches_transactions_purchase_id",
                    column: x => x.purchase_transaction_id,
                    principalTable: "investment_transactions",
                    principalColumn: "id",
                    onDelete: ReferentialAction.Restrict);
                table.ForeignKey(
                    name: "fk_tax_lot_matches_transactions_sale_id",
                    column: x => x.sale_transaction_id,
                    principalTable: "investment_transactions",
                    principalColumn: "id",
                    onDelete: ReferentialAction.Restrict);
            });

        migrationBuilder.CreateIndex(
            name: "IX_annual_preparation_drafts_owner_account_id_tax_year_created~",
            table: "annual_preparation_drafts",
            columns: new[] { "owner_account_id", "tax_year", "created_at_utc" });

        migrationBuilder.CreateIndex(
            name: "IX_configured_tax_reports_settings_id",
            table: "configured_tax_reports",
            column: "settings_id");

        migrationBuilder.CreateIndex(
            name: "IX_configured_tax_reports_source_report_id_created_at_utc",
            table: "configured_tax_reports",
            columns: new[] { "source_report_id", "created_at_utc" });

        migrationBuilder.CreateIndex(
            name: "ix_tax_calculation_runs_portfolio_year_created",
            table: "tax_calculation_runs",
            columns: new[] { "portfolio_id", "tax_year", "created_at_utc" });

        migrationBuilder.CreateIndex(
            name: "ix_tax_lot_matches_purchase_transaction_id",
            table: "tax_lot_match_snapshots",
            column: "purchase_transaction_id");

        migrationBuilder.CreateIndex(
            name: "ix_tax_lot_matches_sale_transaction_id",
            table: "tax_lot_match_snapshots",
            column: "sale_transaction_id");

        migrationBuilder.CreateIndex(
            name: "ux_tax_lot_matches_run_purchase_sale",
            table: "tax_lot_match_snapshots",
            columns: new[] { "tax_calculation_run_id", "purchase_transaction_id", "sale_transaction_id" },
            unique: true);
    }
}
