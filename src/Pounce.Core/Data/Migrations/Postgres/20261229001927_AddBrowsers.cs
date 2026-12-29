using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Pounce.Core.Data.Migrations.Postgres
{
    /// <inheritdoc />
    public partial class AddBrowsers : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "notification_browser",
                schema: "pounce",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    owner_id = table.Column<Guid>(type: "uuid", nullable: false),
                    name = table.Column<string>(type: "text", nullable: false),
                    settings = table.Column<string>(type: "text", nullable: false),
                    created_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    removed_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_notification_browser", x => x.id);
                });

            migrationBuilder.CreateIndex(
                name: "ix_notification_browser_owner_id",
                schema: "pounce",
                table: "notification_browser",
                column: "owner_id");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "notification_browser",
                schema: "pounce");
        }
    }
}
