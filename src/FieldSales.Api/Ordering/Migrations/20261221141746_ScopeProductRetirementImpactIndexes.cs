using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace FieldSales.Api.Ordering.Migrations
{
    /// <inheritdoc />
    public partial class ScopeProductRetirementImpactIndexes : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateIndex(
                name: "IX_ReceivedCallStockEntries_ProductId_Count",
                table: "ReceivedCallStockEntries",
                columns: new[] { "ProductId", "Count" });

            migrationBuilder.CreateIndex(
                name: "IX_ReceivedCalls_FollowUpOf",
                table: "ReceivedCalls",
                column: "FollowUpOf",
                filter: "[FollowUpOf] IS NOT NULL")
                .Annotation("SqlServer:Include", new[] { "LocationId" });

            migrationBuilder.CreateIndex(
                name: "IX_Orders_Status_AcceptedUtc",
                table: "Orders",
                columns: new[] { "Status", "AcceptedUtc" });
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropIndex(
                name: "IX_ReceivedCallStockEntries_ProductId_Count",
                table: "ReceivedCallStockEntries");

            migrationBuilder.DropIndex(
                name: "IX_ReceivedCalls_FollowUpOf",
                table: "ReceivedCalls");

            migrationBuilder.DropIndex(
                name: "IX_Orders_Status_AcceptedUtc",
                table: "Orders");
        }
    }
}
