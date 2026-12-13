using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace FieldSales.Api.Ordering.Migrations
{
    /// <inheritdoc />
    public partial class AddOrderRemovedLines : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "OrderRemovedLines",
                columns: table => new
                {
                    OrderId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    LineId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    ProductId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    Reason = table.Column<string>(type: "varchar(20)", unicode: false, maxLength: 20, nullable: false),
                    ReasonText = table.Column<string>(type: "nvarchar(100)", maxLength: 100, nullable: false),
                    RemovedUtc = table.Column<DateTimeOffset>(type: "datetimeoffset", nullable: false),
                    ToldUtc = table.Column<DateTimeOffset>(type: "datetimeoffset", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_OrderRemovedLines", x => new { x.OrderId, x.LineId });
                    table.CheckConstraint("CK_OrderRemovedLines_Line", "[LineId] <> '00000000-0000-0000-0000-000000000000' AND [ProductId] <> '00000000-0000-0000-0000-000000000000'\nAND [Reason] IN ('Retired', 'NoActiveRange') AND LEN([ReasonText]) > 0 AND DATEPART(TZOFFSET, [RemovedUtc]) = 0\nAND ([ToldUtc] IS NULL OR DATEPART(TZOFFSET, [ToldUtc]) = 0)");
                    table.ForeignKey(
                        name: "FK_OrderRemovedLines_Orders_OrderId",
                        column: x => x.OrderId,
                        principalTable: "Orders",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                });

            // A removed line is recorded at acceptance and kept as recorded (T-8.4.1): a row is never removed, and only ToldUtc
            // changes, when the rep confirms they told the customer (WI-081).
            migrationBuilder.Sql($"""
                CREATE TRIGGER [{OrderingDbContext.OrderRemovedLinesRecordTrigger}]
                ON [OrderRemovedLines] AFTER UPDATE, DELETE
                AS
                BEGIN
                    SET NOCOUNT ON;
                    IF (EXISTS (SELECT 1 FROM deleted) AND NOT EXISTS (SELECT 1 FROM inserted))
                        OR UPDATE([OrderId]) OR UPDATE([LineId]) OR UPDATE([ProductId]) OR UPDATE([Reason])
                        OR UPDATE([ReasonText]) OR UPDATE([RemovedUtc])
                        THROW 51074, 'Removed order lines are kept as recorded; only ToldUtc may change.', 1;
                END
                """);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "OrderRemovedLines");
        }
    }
}
