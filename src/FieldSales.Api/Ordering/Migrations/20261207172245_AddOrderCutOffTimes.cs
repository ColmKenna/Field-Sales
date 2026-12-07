using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace FieldSales.Api.Ordering.Migrations
{
    /// <inheritdoc />
    public partial class AddOrderCutOffTimes : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<DateTimeOffset>(
                name: "AcceptedUtc",
                table: "Orders",
                type: "datetimeoffset",
                nullable: true);

            migrationBuilder.AddColumn<DateTimeOffset>(
                name: "DueUtc",
                table: "Orders",
                type: "datetimeoffset",
                nullable: true);

            migrationBuilder.CreateIndex(
                name: "IX_Orders_Status_DueUtc",
                table: "Orders",
                columns: new[] { "Status", "DueUtc" });

            migrationBuilder.AddCheckConstraint(
                name: "CK_Orders_Acceptance",
                table: "Orders",
                sql: "([DueUtc] IS NULL OR DATEPART(TZOFFSET, [DueUtc]) = 0)\nAND (([Status] = 'Accepted' AND [AcceptedUtc] IS NOT NULL AND DATEPART(TZOFFSET, [AcceptedUtc]) = 0)\n    OR ([Status] <> 'Accepted' AND [AcceptedUtc] IS NULL))");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropIndex(
                name: "IX_Orders_Status_DueUtc",
                table: "Orders");

            migrationBuilder.DropCheckConstraint(
                name: "CK_Orders_Acceptance",
                table: "Orders");

            migrationBuilder.DropColumn(
                name: "AcceptedUtc",
                table: "Orders");

            migrationBuilder.DropColumn(
                name: "DueUtc",
                table: "Orders");
        }
    }
}
