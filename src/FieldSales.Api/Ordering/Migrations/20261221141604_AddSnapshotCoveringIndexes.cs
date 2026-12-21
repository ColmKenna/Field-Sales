using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace FieldSales.Api.Ordering.Migrations
{
    /// <inheritdoc />
    public partial class AddSnapshotCoveringIndexes : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateIndex(
                name: "IX_ReceivedCalls_FollowUpOf",
                table: "ReceivedCalls",
                column: "FollowUpOf",
                filter: "[FollowUpOf] IS NOT NULL")
                .Annotation("SqlServer:Include", new[] { "LocationId" });

            migrationBuilder.CreateIndex(
                name: "IX_Orders_CapturingRep_ReceivedUtc",
                table: "Orders",
                columns: new[] { "CapturingRep", "ReceivedUtc" })
                .Annotation("SqlServer:Include", new[] { "LocationId", "Status", "RejectionReason", "TakenOn" });

            migrationBuilder.CreateIndex(
                name: "IX_Orders_LocationId_TakenOn",
                table: "Orders",
                columns: new[] { "LocationId", "TakenOn" });
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropIndex(
                name: "IX_ReceivedCalls_FollowUpOf",
                table: "ReceivedCalls");

            migrationBuilder.DropIndex(
                name: "IX_Orders_CapturingRep_ReceivedUtc",
                table: "Orders");

            migrationBuilder.DropIndex(
                name: "IX_Orders_LocationId_TakenOn",
                table: "Orders");
        }
    }
}
