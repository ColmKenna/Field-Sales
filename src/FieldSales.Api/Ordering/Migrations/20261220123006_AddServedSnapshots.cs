using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace FieldSales.Api.Ordering.Migrations
{
    /// <inheritdoc />
    public partial class AddServedSnapshots : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "ServedSnapshots",
                columns: table => new
                {
                    RepSubject = table.Column<string>(type: "nvarchar(450)", maxLength: 450, nullable: false, collation: "Latin1_General_100_BIN2"),
                    BuiltUtc = table.Column<DateTimeOffset>(type: "datetimeoffset", nullable: false),
                    Facts = table.Column<byte[]>(type: "varbinary(max)", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_ServedSnapshots", x => new { x.RepSubject, x.BuiltUtc });
                    table.CheckConstraint("CK_ServedSnapshots_Snapshot", "LEN([RepSubject]) > 0 AND DATEPART(TZOFFSET, [BuiltUtc]) = 0 AND DATALENGTH([Facts]) > 0");
                });
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "ServedSnapshots");
        }
    }
}
