using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Pounce.Core.Data.Migrations.Postgres
{
    /// <inheritdoc />
    public partial class TrackMissingListings : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<DateTimeOffset>(
                name: "last_found_at",
                schema: "pounce",
                table: "listing",
                type: "timestamp with time zone",
                nullable: true);

            migrationBuilder.AddColumn<DateTimeOffset>(
                name: "not_found_since",
                schema: "pounce",
                table: "listing",
                type: "timestamp with time zone",
                nullable: true);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropColumn(
                name: "last_found_at",
                schema: "pounce",
                table: "listing");

            migrationBuilder.DropColumn(
                name: "not_found_since",
                schema: "pounce",
                table: "listing");
        }
    }
}
