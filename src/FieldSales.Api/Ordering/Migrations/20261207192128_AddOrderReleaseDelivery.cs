using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace FieldSales.Api.Ordering.Migrations
{
    /// <inheritdoc />
    public partial class AddOrderReleaseDelivery : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<DateTimeOffset>(
                name: "ConfirmedUtc",
                table: "OrderReleaseRequests",
                type: "datetimeoffset",
                nullable: true);

            migrationBuilder.AddColumn<DateTimeOffset>(
                name: "LastAttemptUtc",
                table: "OrderReleaseRequests",
                type: "datetimeoffset",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "LastFailure",
                table: "OrderReleaseRequests",
                type: "nvarchar(1000)",
                maxLength: 1000,
                nullable: true);

            migrationBuilder.AddColumn<DateTimeOffset>(
                name: "RejectedUtc",
                table: "OrderReleaseRequests",
                type: "datetimeoffset",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "WarehouseReference",
                table: "OrderReleaseRequests",
                type: "nvarchar(100)",
                maxLength: 100,
                nullable: true);

            migrationBuilder.CreateTable(
                name: "OrderReleaseLog",
                columns: table => new
                {
                    Id = table.Column<long>(type: "bigint", nullable: false)
                        .Annotation("SqlServer:Identity", "1, 1"),
                    ReleaseId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    OccurredUtc = table.Column<DateTimeOffset>(type: "datetimeoffset", nullable: false),
                    Kind = table.Column<string>(type: "varchar(20)", unicode: false, maxLength: 20, nullable: false),
                    Detail = table.Column<string>(type: "nvarchar(1000)", maxLength: 1000, nullable: true),
                    Actor = table.Column<string>(type: "nvarchar(450)", maxLength: 450, nullable: true, collation: "Latin1_General_100_BIN2")
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_OrderReleaseLog", x => x.Id);
                    table.CheckConstraint("CK_OrderReleaseLog_Entry", "DATEPART(TZOFFSET, [OccurredUtc]) = 0");
                    table.ForeignKey(
                        name: "FK_OrderReleaseLog_OrderReleaseRequests_ReleaseId",
                        column: x => x.ReleaseId,
                        principalTable: "OrderReleaseRequests",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.AddCheckConstraint(
                name: "CK_OrderReleaseRequests_Outcome",
                table: "OrderReleaseRequests",
                sql: "(([Status] = 'Confirmed' AND [ConfirmedUtc] IS NOT NULL AND LEN([WarehouseReference]) > 0)\n    OR ([Status] <> 'Confirmed' AND [ConfirmedUtc] IS NULL AND [WarehouseReference] IS NULL))\nAND (([Status] = 'Rejected' AND [RejectedUtc] IS NOT NULL) OR ([Status] <> 'Rejected' AND [RejectedUtc] IS NULL))");

            migrationBuilder.CreateIndex(
                name: "IX_OrderReleaseLog_ReleaseId_OccurredUtc",
                table: "OrderReleaseLog",
                columns: new[] { "ReleaseId", "OccurredUtc" });

            // The release log is audit: entries are only ever added (T-7.1.1).
            migrationBuilder.Sql($"""
                CREATE TRIGGER [{OrderingDbContext.OrderReleaseLogAppendOnlyTrigger}]
                ON [OrderReleaseLog] INSTEAD OF UPDATE, DELETE
                AS
                BEGIN
                    SET NOCOUNT ON;
                    THROW 51068, 'Order release log entries are append-only.', 1;
                END
                """);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "OrderReleaseLog");

            migrationBuilder.DropCheckConstraint(
                name: "CK_OrderReleaseRequests_Outcome",
                table: "OrderReleaseRequests");

            migrationBuilder.DropColumn(
                name: "ConfirmedUtc",
                table: "OrderReleaseRequests");

            migrationBuilder.DropColumn(
                name: "LastAttemptUtc",
                table: "OrderReleaseRequests");

            migrationBuilder.DropColumn(
                name: "LastFailure",
                table: "OrderReleaseRequests");

            migrationBuilder.DropColumn(
                name: "RejectedUtc",
                table: "OrderReleaseRequests");

            migrationBuilder.DropColumn(
                name: "WarehouseReference",
                table: "OrderReleaseRequests");
        }
    }
}
