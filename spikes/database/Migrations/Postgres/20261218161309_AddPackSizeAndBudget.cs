using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace DatabaseSpike.Migrations.Postgres
{
    /// <inheritdoc />
    public partial class AddPackSizeAndBudget : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropIndex(
                name: "IX_price_point_listing_id",
                table: "price_point");

            migrationBuilder.AddColumn<int>(
                name: "pack_size",
                table: "watch_listing",
                type: "integer",
                nullable: false,
                defaultValue: 1);

            migrationBuilder.CreateTable(
                name: "budget_usage",
                columns: table => new
                {
                    scope = table.Column<string>(type: "text", nullable: false),
                    month = table.Column<DateOnly>(type: "date", nullable: false),
                    limit_gbp = table.Column<decimal>(type: "numeric(12,4)", precision: 12, scale: 4, nullable: false),
                    spent_gbp = table.Column<decimal>(type: "numeric(12,4)", precision: 12, scale: 4, nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_budget_usage", x => new { x.scope, x.month });
                });

            migrationBuilder.CreateIndex(
                name: "IX_price_point_listing_id_checked_at",
                table: "price_point",
                columns: new[] { "listing_id", "checked_at" });
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "budget_usage");

            migrationBuilder.DropIndex(
                name: "IX_price_point_listing_id_checked_at",
                table: "price_point");

            migrationBuilder.DropColumn(
                name: "pack_size",
                table: "watch_listing");

            migrationBuilder.CreateIndex(
                name: "IX_price_point_listing_id",
                table: "price_point",
                column: "listing_id");
        }
    }
}
