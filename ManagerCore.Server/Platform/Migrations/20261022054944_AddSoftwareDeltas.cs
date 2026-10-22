using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace ManagerCore.Server.Platform.Migrations
{
    /// <inheritdoc />
    public partial class AddSoftwareDeltas : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "Deltas",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "TEXT", nullable: false),
                    SoftwareId = table.Column<Guid>(type: "TEXT", nullable: false),
                    FromReleaseId = table.Column<Guid>(type: "TEXT", nullable: false),
                    ToReleaseId = table.Column<Guid>(type: "TEXT", nullable: false),
                    Algorithm = table.Column<string>(type: "TEXT", nullable: false),
                    Status = table.Column<string>(type: "TEXT", nullable: false),
                    Size = table.Column<long>(type: "INTEGER", nullable: false),
                    Sha256 = table.Column<string>(type: "TEXT", nullable: false),
                    Reason = table.Column<string>(type: "TEXT", nullable: true),
                    CreatedUtc = table.Column<DateTime>(type: "TEXT", nullable: false),
                    UpdatedUtc = table.Column<DateTime>(type: "TEXT", nullable: false),
                    StartedUtc = table.Column<DateTime>(type: "TEXT", nullable: true),
                    CompletedUtc = table.Column<DateTime>(type: "TEXT", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_Deltas", x => x.Id);
                    table.ForeignKey(
                        name: "FK_Deltas_Releases_FromReleaseId",
                        column: x => x.FromReleaseId,
                        principalTable: "Releases",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_Deltas_Releases_ToReleaseId",
                        column: x => x.ToReleaseId,
                        principalTable: "Releases",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_Deltas_Software_SoftwareId",
                        column: x => x.SoftwareId,
                        principalTable: "Software",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateIndex(
                name: "IX_Deltas_FromReleaseId_ToReleaseId",
                table: "Deltas",
                columns: new[] { "FromReleaseId", "ToReleaseId" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_Deltas_SoftwareId",
                table: "Deltas",
                column: "SoftwareId");

            migrationBuilder.CreateIndex(
                name: "IX_Deltas_Status_CreatedUtc",
                table: "Deltas",
                columns: new[] { "Status", "CreatedUtc" });

            migrationBuilder.CreateIndex(
                name: "IX_Deltas_ToReleaseId",
                table: "Deltas",
                column: "ToReleaseId");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "Deltas");
        }
    }
}
