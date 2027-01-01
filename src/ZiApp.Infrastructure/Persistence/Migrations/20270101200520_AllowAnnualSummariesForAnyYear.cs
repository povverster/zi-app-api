using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace ZiApp.Infrastructure.Persistence.Migrations;

/// <inheritdoc />
public partial class AllowAnnualSummariesForAnyYear : Migration
{
    /// <inheritdoc />
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropCheckConstraint(
            name: "ck_annual_preparation_year",
            table: "annual_preparation_drafts");

        migrationBuilder.AddCheckConstraint(
            name: "ck_annual_preparation_year",
            table: "annual_preparation_drafts",
            sql: "tax_year BETWEEN 2000 AND 9998");
    }

    /// <inheritdoc />
    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.Sql("""
            DO $$
            BEGIN
                LOCK TABLE annual_preparation_drafts IN ACCESS EXCLUSIVE MODE;
                IF EXISTS (SELECT 1 FROM annual_preparation_drafts WHERE tax_year <> 2025) THEN
                    RAISE EXCEPTION 'Downgrade would reject saved annual summaries of other years. Use a forward migration.';
                END IF;
            END $$;
            """);
        migrationBuilder.DropCheckConstraint(
            name: "ck_annual_preparation_year",
            table: "annual_preparation_drafts");

        migrationBuilder.AddCheckConstraint(
            name: "ck_annual_preparation_year",
            table: "annual_preparation_drafts",
            sql: "tax_year = 2025");
    }
}
