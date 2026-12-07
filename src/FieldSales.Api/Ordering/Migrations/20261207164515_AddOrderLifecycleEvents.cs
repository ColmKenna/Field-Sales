using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace FieldSales.Api.Ordering.Migrations
{
    /// <inheritdoc />
    public partial class AddOrderLifecycleEvents : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "OrderLifecycleEvents",
                columns: table => new
                {
                    OrderId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    Sequence = table.Column<int>(type: "int", nullable: false),
                    FromStatus = table.Column<string>(type: "varchar(20)", unicode: false, maxLength: 20, nullable: true),
                    ToStatus = table.Column<string>(type: "varchar(20)", unicode: false, maxLength: 20, nullable: false),
                    Cause = table.Column<string>(type: "varchar(20)", unicode: false, maxLength: 20, nullable: false),
                    OccurredUtc = table.Column<DateTimeOffset>(type: "datetimeoffset", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_OrderLifecycleEvents", x => new { x.OrderId, x.Sequence });
                    table.CheckConstraint("CK_OrderLifecycleEvents_Step", "[Sequence] >= 1 AND DATEPART(TZOFFSET, [OccurredUtc]) = 0\nAND (([Sequence] = 1 AND [FromStatus] IS NULL) OR ([Sequence] > 1 AND [FromStatus] IS NOT NULL))");
                    table.ForeignKey(
                        name: "FK_OrderLifecycleEvents_Orders_OrderId",
                        column: x => x.OrderId,
                        principalTable: "Orders",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                });

            // Lifecycle history is audit: rows are only ever added (T-7.1.1). Orders received before this migration keep
            // no history; no backfill policy was approved.
            migrationBuilder.Sql($"""
                CREATE TRIGGER [{OrderingDbContext.OrderLifecycleAppendOnlyTrigger}]
                ON [OrderLifecycleEvents] INSTEAD OF UPDATE, DELETE
                AS
                BEGIN
                    SET NOCOUNT ON;
                    THROW 51067, 'Order lifecycle events are append-only.', 1;
                END
                """);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "OrderLifecycleEvents");
        }
    }
}
