using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace FieldSales.Api.Ordering.Migrations
{
    /// <inheritdoc />
    public partial class AddOrderEffectiveDate : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<DateTimeOffset>(
                name: "EffectiveDateUtc",
                table: "Orders",
                type: "datetimeoffset",
                nullable: false,
                computedColumnSql: "COALESCE([DueUtc], [ReceivedUtc])",
                stored: true);

            migrationBuilder.CreateIndex(
                name: "IX_Orders_EffectiveDateUtc_Status",
                table: "Orders",
                columns: new[] { "EffectiveDateUtc", "Status" })
                .Annotation("SqlServer:Include", new[] { "LocationId", "CapturingRep", "ReceivedUtc", "DueUtc" });
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropIndex(
                name: "IX_Orders_EffectiveDateUtc_Status",
                table: "Orders");

            migrationBuilder.DropColumn(
                name: "EffectiveDateUtc",
                table: "Orders");
        }
    }
}
