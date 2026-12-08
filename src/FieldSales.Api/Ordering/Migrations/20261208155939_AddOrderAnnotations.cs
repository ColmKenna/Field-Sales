using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace FieldSales.Api.Ordering.Migrations
{
    /// <inheritdoc />
    public partial class AddOrderAnnotations : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "OrderAnnotations",
                columns: table => new
                {
                    OrderId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    Position = table.Column<int>(type: "int", nullable: false),
                    Kind = table.Column<string>(type: "varchar(40)", unicode: false, maxLength: 40, nullable: false),
                    Rank = table.Column<int>(type: "int", nullable: false),
                    Text = table.Column<string>(type: "nvarchar(300)", maxLength: 300, nullable: false),
                    RecordedUtc = table.Column<DateTimeOffset>(type: "datetimeoffset", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_OrderAnnotations", x => new { x.OrderId, x.Position });
                    table.CheckConstraint("CK_OrderAnnotations_Note", "[Position] >= 1 AND LEN([Kind]) > 0 AND LEN([Text]) > 0 AND DATEPART(TZOFFSET, [RecordedUtc]) = 0");
                    table.ForeignKey(
                        name: "FK_OrderAnnotations_Orders_OrderId",
                        column: x => x.OrderId,
                        principalTable: "Orders",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                });

            // Notes are recorded with the order at acceptance and never recalculated (T-7.4.1): rows are only ever added.
            migrationBuilder.Sql($"""
                CREATE TRIGGER [{OrderingDbContext.OrderAnnotationsAppendOnlyTrigger}]
                ON [OrderAnnotations] INSTEAD OF UPDATE, DELETE
                AS
                BEGIN
                    SET NOCOUNT ON;
                    THROW 51073, 'Order annotations are append-only.', 1;
                END
                """);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "OrderAnnotations");
        }
    }
}
