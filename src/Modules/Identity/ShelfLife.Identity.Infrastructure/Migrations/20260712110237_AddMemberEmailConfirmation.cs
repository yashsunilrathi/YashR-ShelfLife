using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace ShelfLife.Identity.Infrastructure.Migrations
{
    /// <inheritdoc />
    public partial class AddMemberEmailConfirmation : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<Guid>(
                name: "ConfirmationToken",
                schema: "identity",
                table: "Members",
                type: "uniqueidentifier",
                nullable: true);

            migrationBuilder.AddColumn<DateTimeOffset>(
                name: "ConfirmationTokenExpiresAt",
                schema: "identity",
                table: "Members",
                type: "datetimeoffset",
                nullable: true);

            migrationBuilder.AddColumn<bool>(
                name: "EmailConfirmed",
                schema: "identity",
                table: "Members",
                type: "bit",
                nullable: false,
                defaultValue: false);

            // Grandfather accounts created before email confirmation existed — treat them as
            // already confirmed so the optional login gate never locks out pre-existing users.
            migrationBuilder.Sql("UPDATE [identity].[Members] SET [EmailConfirmed] = 1;");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropColumn(
                name: "ConfirmationToken",
                schema: "identity",
                table: "Members");

            migrationBuilder.DropColumn(
                name: "ConfirmationTokenExpiresAt",
                schema: "identity",
                table: "Members");

            migrationBuilder.DropColumn(
                name: "EmailConfirmed",
                schema: "identity",
                table: "Members");
        }
    }
}
