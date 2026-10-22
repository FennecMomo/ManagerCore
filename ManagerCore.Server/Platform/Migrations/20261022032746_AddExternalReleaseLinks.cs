using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace ManagerCore.Server.Platform.Migrations
{
    /// <inheritdoc />
    public partial class AddExternalReleaseLinks : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<string>(
                name: "ExternalUrl",
                table: "Releases",
                type: "TEXT",
                nullable: true);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropColumn(
                name: "ExternalUrl",
                table: "Releases");
        }
    }
}
