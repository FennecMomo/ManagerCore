using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace ManagerCore.Server.Platform.Migrations
{
    /// <inheritdoc />
    public partial class AddSoftwareWebsite : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<string>(
                name: "WebsiteUrl",
                table: "Software",
                type: "TEXT",
                nullable: true);

            // Upgrade existing link publications once; later edits/clears remain independent of release history.
            migrationBuilder.Sql("""
                UPDATE "Software"
                SET "WebsiteUrl" = (
                    SELECT "ExternalUrl" FROM "Releases"
                    WHERE "Releases"."SoftwareId" = "Software"."Id" AND "ExternalUrl" IS NOT NULL
                    ORDER BY "PublishedUtc" DESC, "Id" DESC LIMIT 1
                )
                WHERE "WebsiteUrl" IS NULL;
                """);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropColumn(
                name: "WebsiteUrl",
                table: "Software");
        }
    }
}
