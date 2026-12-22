using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace FieldSales.Api.Ordering.Migrations
{
    /// <inheritdoc />
    public partial class AddOrderProductUnits : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "OrderProductUnits",
                columns: table => new
                {
                    OrderId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    ProductId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    Unit = table.Column<string>(type: "varchar(20)", unicode: false, maxLength: 20, nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_OrderProductUnits", x => new { x.OrderId, x.ProductId, x.Unit });
                    table.CheckConstraint("CK_OrderProductUnits_Entry", "[OrderId] <> '00000000-0000-0000-0000-000000000000' AND [ProductId] <> '00000000-0000-0000-0000-000000000000' AND LEN([Unit]) > 0");
                    table.ForeignKey(
                        name: "FK_OrderProductUnits_Orders_OrderId",
                        column: x => x.OrderId,
                        principalTable: "Orders",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateIndex(
                name: "IX_OrderProductUnits_ProductId_Unit",
                table: "OrderProductUnits",
                columns: new[] { "ProductId", "Unit" });

            // Backfill all historical orders using the exact OPENJSON extraction and distinct (OrderId, ProductId, Unit) rules.
            migrationBuilder.Sql("""
                INSERT INTO [OrderProductUnits] ([OrderId], [ProductId], [Unit])
                SELECT DISTINCT [o].[Id], [line].[ProductId], [line].[Unit]
                FROM [Orders] AS [o]
                INNER JOIN [ReceivedWork] AS [w] ON [w].[Id] = [o].[Id]
                CROSS APPLY OPENJSON([w].[Body], '$.lines')
                    WITH ([ProductId] uniqueidentifier '$.productId', [Unit] nvarchar(20) '$.unit') AS [line]
                WHERE [line].[ProductId] IS NOT NULL
                    AND [line].[ProductId] <> '00000000-0000-0000-0000-000000000000'
                    AND [line].[Unit] IS NOT NULL
                    AND LEN([line].[Unit]) > 0;
                """);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "OrderProductUnits");
        }
    }
}
