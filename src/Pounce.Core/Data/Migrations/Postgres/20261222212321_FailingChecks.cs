using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Pounce.Core.Data.Migrations.Postgres
{
    /// <inheritdoc />
    public partial class FailingChecks : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<DateTimeOffset>(
                name: "drop_due_at",
                schema: "pounce",
                table: "listing",
                type: "timestamp with time zone",
                nullable: true);

            migrationBuilder.AddColumn<DateTimeOffset>(
                name: "failing_since",
                schema: "pounce",
                table: "listing",
                type: "timestamp with time zone",
                nullable: true);

            migrationBuilder.AddColumn<DateTimeOffset>(
                name: "forwarded_at",
                schema: "pounce",
                table: "alert",
                type: "timestamp with time zone",
                nullable: true);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropColumn(
                name: "drop_due_at",
                schema: "pounce",
                table: "listing");

            migrationBuilder.DropColumn(
                name: "failing_since",
                schema: "pounce",
                table: "listing");

            migrationBuilder.DropColumn(
                name: "forwarded_at",
                schema: "pounce",
                table: "alert");
        }
    }
}
