using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Pounce.Core.Data.Migrations.Postgres
{
    /// <inheritdoc />
    public partial class InitialTables : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.EnsureSchema(
                name: "pounce");

            migrationBuilder.CreateTable(
                name: "shop",
                schema: "pounce",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    name = table.Column<string>(type: "text", nullable: false),
                    source = table.Column<string>(type: "text", nullable: false),
                    external_id = table.Column<string>(type: "text", nullable: false),
                    enabled = table.Column<bool>(type: "boolean", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_shop", x => x.id);
                });

            migrationBuilder.CreateTable(
                name: "listing",
                schema: "pounce",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    shop_id = table.Column<Guid>(type: "uuid", nullable: false),
                    source = table.Column<string>(type: "text", nullable: false),
                    external_id = table.Column<string>(type: "text", nullable: false),
                    barcode = table.Column<string>(type: "text", nullable: true),
                    part_number = table.Column<string>(type: "text", nullable: true),
                    next_check_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    last_checked_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_listing", x => x.id);
                    table.ForeignKey(
                        name: "fk_listing_shop_shop_id",
                        column: x => x.shop_id,
                        principalSchema: "pounce",
                        principalTable: "shop",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "price_point",
                schema: "pounce",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    listing_id = table.Column<Guid>(type: "uuid", nullable: false),
                    checked_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    price = table.Column<decimal>(type: "numeric(12,2)", precision: 12, scale: 2, nullable: false),
                    currency = table.Column<string>(type: "text", nullable: false),
                    delivery = table.Column<decimal>(type: "numeric(12,2)", precision: 12, scale: 2, nullable: true),
                    in_stock = table.Column<bool>(type: "boolean", nullable: true),
                    condition = table.Column<string>(type: "text", nullable: false),
                    seller = table.Column<string>(type: "text", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_price_point", x => x.id);
                    table.ForeignKey(
                        name: "fk_price_point_listing_listing_id",
                        column: x => x.listing_id,
                        principalSchema: "pounce",
                        principalTable: "listing",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateIndex(
                name: "ix_listing_next_check_at",
                schema: "pounce",
                table: "listing",
                column: "next_check_at");

            migrationBuilder.CreateIndex(
                name: "ix_listing_shop_id",
                schema: "pounce",
                table: "listing",
                column: "shop_id");

            migrationBuilder.CreateIndex(
                name: "ix_listing_source_shop_id_external_id",
                schema: "pounce",
                table: "listing",
                columns: new[] { "source", "shop_id", "external_id" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "ix_price_point_listing_id_checked_at",
                schema: "pounce",
                table: "price_point",
                columns: new[] { "listing_id", "checked_at" });

            migrationBuilder.CreateIndex(
                name: "ix_shop_source_external_id",
                schema: "pounce",
                table: "shop",
                columns: new[] { "source", "external_id" },
                unique: true);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "price_point",
                schema: "pounce");

            migrationBuilder.DropTable(
                name: "listing",
                schema: "pounce");

            migrationBuilder.DropTable(
                name: "shop",
                schema: "pounce");
        }
    }
}
