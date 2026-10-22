using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace ManagerCore.Server.Platform.Migrations
{
    /// <inheritdoc />
    public partial class FeedbackAutoRegistration : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<bool>(
                name: "IsListed",
                table: "Software",
                type: "INTEGER",
                nullable: false,
                defaultValue: true);

            migrationBuilder.AddColumn<bool>(
                name: "RequiresRegistrationTicket",
                table: "Software",
                type: "INTEGER",
                nullable: false,
                defaultValue: false);

            migrationBuilder.AddColumn<string>(
                name: "SoftwareKey",
                table: "Software",
                type: "TEXT",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "Source",
                table: "Feedback",
                type: "TEXT",
                nullable: false,
                defaultValue: "api");

            migrationBuilder.CreateIndex(
                name: "IX_Software_OwnerId_SoftwareKey",
                table: "Software",
                columns: new[] { "OwnerId", "SoftwareKey" },
                unique: true);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropIndex(
                name: "IX_Software_OwnerId_SoftwareKey",
                table: "Software");

            migrationBuilder.DropColumn(
                name: "IsListed",
                table: "Software");

            migrationBuilder.DropColumn(
                name: "RequiresRegistrationTicket",
                table: "Software");

            migrationBuilder.DropColumn(
                name: "SoftwareKey",
                table: "Software");

            migrationBuilder.DropColumn(
                name: "Source",
                table: "Feedback");
        }
    }
}
