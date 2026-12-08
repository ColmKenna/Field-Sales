using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace FieldSales.Api.Ordering.Migrations
{
    /// <inheritdoc />
    public partial class AddOrderDespatches : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "OrderDespatches",
                columns: table => new
                {
                    OrderId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    Number = table.Column<int>(type: "int", nullable: false),
                    DespatchedOn = table.Column<DateOnly>(type: "date", nullable: false),
                    RecordedUtc = table.Column<DateTimeOffset>(type: "datetimeoffset", nullable: false),
                    Source = table.Column<string>(type: "varchar(20)", unicode: false, maxLength: 20, nullable: false),
                    RecordedBy = table.Column<string>(type: "nvarchar(450)", maxLength: 450, nullable: true, collation: "Latin1_General_100_BIN2")
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_OrderDespatches", x => new { x.OrderId, x.Number });
                    table.CheckConstraint("CK_OrderDespatches_Despatch", "[Number] >= 1 AND DATEPART(TZOFFSET, [RecordedUtc]) = 0\nAND (([Source] = 'HeadOffice' AND LEN([RecordedBy]) > 0) OR [Source] <> 'HeadOffice')");
                    table.ForeignKey(
                        name: "FK_OrderDespatches_Orders_OrderId",
                        column: x => x.OrderId,
                        principalTable: "Orders",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "OrderDespatchLines",
                columns: table => new
                {
                    OrderId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    Number = table.Column<int>(type: "int", nullable: false),
                    LineId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    Quantity = table.Column<decimal>(type: "decimal(18,6)", precision: 18, scale: 6, nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_OrderDespatchLines", x => new { x.OrderId, x.Number, x.LineId });
                    table.CheckConstraint("CK_OrderDespatchLines_Line", "[LineId] <> '00000000-0000-0000-0000-000000000000' AND [Quantity] > 0");
                    table.ForeignKey(
                        name: "FK_OrderDespatchLines_OrderDespatches_OrderId_Number",
                        columns: x => new { x.OrderId, x.Number },
                        principalTable: "OrderDespatches",
                        principalColumns: new[] { "OrderId", "Number" },
                        onDelete: ReferentialAction.Restrict);
                });

            // Despatch history is never overwritten (T-7.3.1): despatches and their lines are only ever added.
            foreach ((string trigger, string table) in new[]
                     {
                         (OrderingDbContext.OrderDespatchesAppendOnlyTrigger, "OrderDespatches"),
                         (OrderingDbContext.OrderDespatchLinesAppendOnlyTrigger, "OrderDespatchLines")
                     })
                migrationBuilder.Sql($"""
                    CREATE TRIGGER [{trigger}]
                    ON [{table}] INSTEAD OF UPDATE, DELETE
                    AS
                    BEGIN
                        SET NOCOUNT ON;
                        THROW 51072, 'Order despatches are append-only.', 1;
                    END
                    """);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "OrderDespatchLines");

            migrationBuilder.DropTable(
                name: "OrderDespatches");
        }
    }
}
