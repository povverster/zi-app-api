using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace ZiApp.Infrastructure.Persistence.Migrations;

/// <inheritdoc />
public partial class AddMarketPriceAnswers : Migration
{
    /// <inheritdoc />
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.CreateTable(
            name: "market_price_answers",
            columns: table => new
            {
                id = table.Column<Guid>(type: "uuid", nullable: false),
                symbol = table.Column<string>(type: "character varying(40)", maxLength: 40, nullable: false),
                asked_at_utc = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                from_day = table.Column<DateOnly>(type: "date", nullable: false),
                milliseconds = table.Column<int>(type: "integer", nullable: false),
                http_status = table.Column<int>(type: "integer", nullable: true),
                error = table.Column<string>(type: "character varying(20)", maxLength: 20, nullable: true),
                days = table.Column<int>(type: "integer", nullable: false)
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_market_price_answers", x => x.id);
            });

        migrationBuilder.CreateIndex(
            name: "ix_market_price_answers_time",
            table: "market_price_answers",
            column: "asked_at_utc");
    }

    /// <inheritdoc />
    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropTable(
            name: "market_price_answers");
    }
}
