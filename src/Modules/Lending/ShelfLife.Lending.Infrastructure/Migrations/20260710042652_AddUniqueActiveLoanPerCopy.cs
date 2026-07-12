using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace ShelfLife.Lending.Infrastructure.Migrations
{
    /// <inheritdoc />
    public partial class AddUniqueActiveLoanPerCopy : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateIndex(
                name: "IX_Loans_CopyId_Active",
                schema: "lending",
                table: "Loans",
                column: "CopyId",
                unique: true,
                filter: "[Status] <> 'Returned'");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropIndex(
                name: "IX_Loans_CopyId_Active",
                schema: "lending",
                table: "Loans");
        }
    }
}
