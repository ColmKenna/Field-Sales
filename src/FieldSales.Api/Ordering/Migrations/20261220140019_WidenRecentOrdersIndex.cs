using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace FieldSales.Api.Ordering.Migrations
{
    /// <inheritdoc />
    public partial class WidenRecentOrdersIndex : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropIndex(
                name: "IX_Orders_LocationId_Status_TakenOn",
                table: "Orders");

            migrationBuilder.CreateIndex(
                name: "IX_Orders_LocationId_Status_TakenOn_ReceivedUtc",
                table: "Orders",
                columns: new[] { "LocationId", "Status", "TakenOn", "ReceivedUtc" });
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropIndex(
                name: "IX_Orders_LocationId_Status_TakenOn_ReceivedUtc",
                table: "Orders");

            migrationBuilder.CreateIndex(
                name: "IX_Orders_LocationId_Status_TakenOn",
                table: "Orders",
                columns: new[] { "LocationId", "Status", "TakenOn" });
        }
    }
}
