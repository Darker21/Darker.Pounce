using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace DatabaseSpike.Migrations.Postgres
{
    /// <inheritdoc />
    public partial class InitialCreate : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "listing",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    source = table.Column<string>(type: "text", nullable: false),
                    shop = table.Column<string>(type: "text", nullable: false),
                    external_id = table.Column<string>(type: "text", nullable: false),
                    last_checked_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_listing", x => x.id);
                });

            migrationBuilder.CreateTable(
                name: "product_watch",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    owner_id = table.Column<Guid>(type: "uuid", nullable: false),
                    name = table.Column<string>(type: "text", nullable: false),
                    target_price = table.Column<decimal>(type: "numeric(12,2)", precision: 12, scale: 2, nullable: false),
                    status = table.Column<int>(type: "integer", nullable: false),
                    expires_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_product_watch", x => x.id);
                });

            migrationBuilder.CreateTable(
                name: "price_point",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    listing_id = table.Column<Guid>(type: "uuid", nullable: false),
                    checked_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    price = table.Column<decimal>(type: "numeric(12,2)", precision: 12, scale: 2, nullable: false),
                    delivery = table.Column<decimal>(type: "numeric(12,2)", precision: 12, scale: 2, nullable: true),
                    in_stock = table.Column<bool>(type: "boolean", nullable: false),
                    condition = table.Column<string>(type: "text", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_price_point", x => x.id);
                    table.ForeignKey(
                        name: "FK_price_point_listing_listing_id",
                        column: x => x.listing_id,
                        principalTable: "listing",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "watch_listing",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    owner_id = table.Column<Guid>(type: "uuid", nullable: false),
                    product_watch_id = table.Column<Guid>(type: "uuid", nullable: false),
                    listing_id = table.Column<Guid>(type: "uuid", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_watch_listing", x => x.id);
                    table.ForeignKey(
                        name: "FK_watch_listing_listing_listing_id",
                        column: x => x.listing_id,
                        principalTable: "listing",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_watch_listing_product_watch_product_watch_id",
                        column: x => x.product_watch_id,
                        principalTable: "product_watch",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateIndex(
                name: "IX_listing_source_shop_external_id",
                table: "listing",
                columns: new[] { "source", "shop", "external_id" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_price_point_listing_id",
                table: "price_point",
                column: "listing_id");

            migrationBuilder.CreateIndex(
                name: "IX_watch_listing_listing_id",
                table: "watch_listing",
                column: "listing_id");

            migrationBuilder.CreateIndex(
                name: "IX_watch_listing_owner_id_listing_id",
                table: "watch_listing",
                columns: new[] { "owner_id", "listing_id" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_watch_listing_product_watch_id",
                table: "watch_listing",
                column: "product_watch_id");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "price_point");

            migrationBuilder.DropTable(
                name: "watch_listing");

            migrationBuilder.DropTable(
                name: "listing");

            migrationBuilder.DropTable(
                name: "product_watch");
        }
    }
}
