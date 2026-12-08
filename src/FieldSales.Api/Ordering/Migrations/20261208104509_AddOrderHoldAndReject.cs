using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace FieldSales.Api.Ordering.Migrations
{
    /// <inheritdoc />
    public partial class AddOrderHoldAndReject : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<string>(
                name: "HeldBy",
                table: "Orders",
                type: "nvarchar(450)",
                maxLength: 450,
                nullable: true,
                collation: "Latin1_General_100_BIN2");

            migrationBuilder.AddColumn<DateTimeOffset>(
                name: "HeldUtc",
                table: "Orders",
                type: "datetimeoffset",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "HoldNote",
                table: "Orders",
                type: "nvarchar(500)",
                maxLength: 500,
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "RejectedBy",
                table: "Orders",
                type: "nvarchar(450)",
                maxLength: 450,
                nullable: true,
                collation: "Latin1_General_100_BIN2");

            migrationBuilder.AddColumn<DateTimeOffset>(
                name: "RejectedUtc",
                table: "Orders",
                type: "datetimeoffset",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "RejectionReason",
                table: "Orders",
                type: "nvarchar(200)",
                maxLength: 200,
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "Actor",
                table: "OrderLifecycleEvents",
                type: "nvarchar(450)",
                maxLength: 450,
                nullable: true,
                collation: "Latin1_General_100_BIN2");

            migrationBuilder.AddCheckConstraint(
                name: "CK_Orders_Decisions",
                table: "Orders",
                sql: "(([HoldNote] IS NULL AND [HeldUtc] IS NULL AND [HeldBy] IS NULL)\n    OR (LEN([HoldNote]) > 0 AND DATEPART(TZOFFSET, [HeldUtc]) = 0 AND LEN([HeldBy]) > 0))\nAND ([Status] <> 'Held' OR [HeldUtc] IS NOT NULL)\nAND (([Status] = 'Rejected' AND LEN([RejectionReason]) > 0 AND DATEPART(TZOFFSET, [RejectedUtc]) = 0 AND LEN([RejectedBy]) > 0)\n    OR ([Status] <> 'Rejected' AND [RejectionReason] IS NULL AND [RejectedUtc] IS NULL AND [RejectedBy] IS NULL))");

            migrationBuilder.AddCheckConstraint(
                name: "CK_OrderLifecycleEvents_Actor",
                table: "OrderLifecycleEvents",
                sql: "([Cause] = 'HeadOffice' AND LEN([Actor]) > 0) OR ([Cause] <> 'HeadOffice' AND [Actor] IS NULL)");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropCheckConstraint(
                name: "CK_Orders_Decisions",
                table: "Orders");

            migrationBuilder.DropCheckConstraint(
                name: "CK_OrderLifecycleEvents_Actor",
                table: "OrderLifecycleEvents");

            migrationBuilder.DropColumn(
                name: "HeldBy",
                table: "Orders");

            migrationBuilder.DropColumn(
                name: "HeldUtc",
                table: "Orders");

            migrationBuilder.DropColumn(
                name: "HoldNote",
                table: "Orders");

            migrationBuilder.DropColumn(
                name: "RejectedBy",
                table: "Orders");

            migrationBuilder.DropColumn(
                name: "RejectedUtc",
                table: "Orders");

            migrationBuilder.DropColumn(
                name: "RejectionReason",
                table: "Orders");

            migrationBuilder.DropColumn(
                name: "Actor",
                table: "OrderLifecycleEvents");
        }
    }
}
