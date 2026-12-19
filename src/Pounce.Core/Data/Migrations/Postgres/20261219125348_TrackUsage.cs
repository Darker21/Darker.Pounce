using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Pounce.Core.Data.Migrations.Postgres
{
    /// <inheritdoc />
    public partial class TrackUsage : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "budget_usage",
                schema: "pounce",
                columns: table => new
                {
                    scope = table.Column<string>(type: "text", nullable: false),
                    month = table.Column<DateOnly>(type: "date", nullable: false),
                    spent_gbp = table.Column<decimal>(type: "numeric(12,4)", precision: 12, scale: 4, nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_budget_usage", x => new { x.scope, x.month });
                });

            migrationBuilder.CreateTable(
                name: "source_usage",
                schema: "pounce",
                columns: table => new
                {
                    source = table.Column<string>(type: "text", nullable: false),
                    period_start = table.Column<DateOnly>(type: "date", nullable: false),
                    requests = table.Column<int>(type: "integer", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_source_usage", x => new { x.source, x.period_start });
                });
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "budget_usage",
                schema: "pounce");

            migrationBuilder.DropTable(
                name: "source_usage",
                schema: "pounce");
        }
    }
}
