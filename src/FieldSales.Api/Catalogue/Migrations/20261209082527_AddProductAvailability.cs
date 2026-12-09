using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace FieldSales.Api.Catalogue.Migrations
{
    /// <inheritdoc />
    public partial class AddProductAvailability : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<string>(
                name: "AvailabilityChangedBy",
                table: "Products",
                type: "nvarchar(200)",
                maxLength: 200,
                nullable: true);

            migrationBuilder.AddColumn<DateTimeOffset>(
                name: "AvailabilityChangedUtc",
                table: "Products",
                type: "datetimeoffset",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "AvailabilityState",
                table: "Products",
                type: "nvarchar(30)",
                maxLength: 30,
                nullable: false,
                defaultValue: "Active"); // Every existing product is Active (WI-076).

            migrationBuilder.AddColumn<DateOnly>(
                name: "ExpectedBack",
                table: "Products",
                type: "date",
                nullable: true);

            migrationBuilder.AddCheckConstraint(
                name: "CK_Products_Availability",
                table: "Products",
                sql: "[AvailabilityState] IN ('Active', 'Discontinuing', 'RunOut', 'TemporarilyUnavailable', 'Unavailable') AND ([ExpectedBack] IS NULL OR [AvailabilityState] = 'TemporarilyUnavailable') AND (([AvailabilityChangedUtc] IS NULL AND [AvailabilityChangedBy] IS NULL) OR (DATEPART(TZOFFSET, [AvailabilityChangedUtc]) = 0 AND LEN([AvailabilityChangedBy]) > 0))");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropCheckConstraint(
                name: "CK_Products_Availability",
                table: "Products");

            migrationBuilder.DropColumn(
                name: "AvailabilityChangedBy",
                table: "Products");

            migrationBuilder.DropColumn(
                name: "AvailabilityChangedUtc",
                table: "Products");

            migrationBuilder.DropColumn(
                name: "AvailabilityState",
                table: "Products");

            migrationBuilder.DropColumn(
                name: "ExpectedBack",
                table: "Products");
        }
    }
}
