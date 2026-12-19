using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Pounce.Core.Data.Migrations.Postgres
{
    /// <inheritdoc />
    public partial class AddWatches : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "user",
                schema: "pounce",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    login_id = table.Column<string>(type: "text", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_user", x => x.id);
                });

            migrationBuilder.CreateTable(
                name: "product_watch",
                schema: "pounce",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    owner_id = table.Column<Guid>(type: "uuid", nullable: false),
                    name = table.Column<string>(type: "text", nullable: false),
                    target_price = table.Column<decimal>(type: "numeric(12,2)", precision: 12, scale: 2, nullable: false),
                    created_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    expires_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_product_watch", x => x.id);
                    table.ForeignKey(
                        name: "fk_product_watch_user_owner_id",
                        column: x => x.owner_id,
                        principalSchema: "pounce",
                        principalTable: "user",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "watch_request",
                schema: "pounce",
                columns: table => new
                {
                    owner_id = table.Column<Guid>(type: "uuid", nullable: false),
                    request_id = table.Column<Guid>(type: "uuid", nullable: false),
                    created_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_watch_request", x => new { x.owner_id, x.request_id });
                    table.ForeignKey(
                        name: "fk_watch_request_user_owner_id",
                        column: x => x.owner_id,
                        principalSchema: "pounce",
                        principalTable: "user",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "watch_listing",
                schema: "pounce",
                columns: table => new
                {
                    owner_id = table.Column<Guid>(type: "uuid", nullable: false),
                    listing_id = table.Column<Guid>(type: "uuid", nullable: false),
                    watch_id = table.Column<Guid>(type: "uuid", nullable: false),
                    pack_size = table.Column<int>(type: "integer", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_watch_listing", x => new { x.owner_id, x.listing_id });
                    table.ForeignKey(
                        name: "fk_watch_listing_listing_listing_id",
                        column: x => x.listing_id,
                        principalSchema: "pounce",
                        principalTable: "listing",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "fk_watch_listing_product_watch_watch_id",
                        column: x => x.watch_id,
                        principalSchema: "pounce",
                        principalTable: "product_watch",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "fk_watch_listing_user_owner_id",
                        column: x => x.owner_id,
                        principalSchema: "pounce",
                        principalTable: "user",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateIndex(
                name: "ix_product_watch_owner_id",
                schema: "pounce",
                table: "product_watch",
                column: "owner_id");

            migrationBuilder.CreateIndex(
                name: "ix_user_login_id",
                schema: "pounce",
                table: "user",
                column: "login_id",
                unique: true);

            migrationBuilder.CreateIndex(
                name: "ix_watch_listing_listing_id",
                schema: "pounce",
                table: "watch_listing",
                column: "listing_id");

            migrationBuilder.CreateIndex(
                name: "ix_watch_listing_watch_id",
                schema: "pounce",
                table: "watch_listing",
                column: "watch_id");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "watch_listing",
                schema: "pounce");

            migrationBuilder.DropTable(
                name: "watch_request",
                schema: "pounce");

            migrationBuilder.DropTable(
                name: "product_watch",
                schema: "pounce");

            migrationBuilder.DropTable(
                name: "user",
                schema: "pounce");
        }
    }
}
