using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace ShelfLife.Catalog.Infrastructure.Migrations
{
    /// <inheritdoc />
    public partial class AddBookTitleIsArchived : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<bool>(
                name: "IsArchived",
                schema: "catalog",
                table: "BookTitles",
                type: "bit",
                nullable: false,
                defaultValue: false);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropColumn(
                name: "IsArchived",
                schema: "catalog",
                table: "BookTitles");
        }
    }
}
