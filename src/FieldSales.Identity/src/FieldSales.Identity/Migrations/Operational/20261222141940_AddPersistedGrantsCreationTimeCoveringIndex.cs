using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace FieldSales.Identity.Migrations.Operational
{
    /// <inheritdoc />
    public partial class AddPersistedGrantsCreationTimeCoveringIndex : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateIndex(
                name: "IX_PersistedGrants_CreationTime_Id",
                table: "PersistedGrants",
                columns: new[] { "CreationTime", "Id" },
                descending: new bool[0])
                .Annotation("SqlServer:Include", new[] { "Key", "Type", "SubjectId", "SessionId", "ClientId", "Description", "Expiration" });
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropIndex(
                name: "IX_PersistedGrants_CreationTime_Id",
                table: "PersistedGrants");
        }
    }
}
