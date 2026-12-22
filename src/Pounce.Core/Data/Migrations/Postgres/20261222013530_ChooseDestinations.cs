using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Pounce.Core.Data.Migrations.Postgres
{
    /// <inheritdoc />
    public partial class ChooseDestinations : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<bool>(
                name: "own_destinations",
                schema: "pounce",
                table: "product_watch",
                type: "boolean",
                nullable: true);

            migrationBuilder.AddColumn<DateTimeOffset>(
                name: "routed_at",
                schema: "pounce",
                table: "alert",
                type: "timestamp with time zone",
                nullable: true);

            migrationBuilder.CreateTable(
                name: "watch_destination",
                schema: "pounce",
                columns: table => new
                {
                    watch_id = table.Column<Guid>(type: "uuid", nullable: false),
                    destination_id = table.Column<Guid>(type: "uuid", nullable: false),
                    owner_id = table.Column<Guid>(type: "uuid", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_watch_destination", x => new { x.watch_id, x.destination_id });
                });
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "watch_destination",
                schema: "pounce");

            migrationBuilder.DropColumn(
                name: "own_destinations",
                schema: "pounce",
                table: "product_watch");

            migrationBuilder.DropColumn(
                name: "routed_at",
                schema: "pounce",
                table: "alert");
        }
    }
}
