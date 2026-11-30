using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace PulseBoard.Incidents.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class AddIncidentWorkspaceOwnership : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<long>(
                name: "OwnerGitHubId",
                schema: "incidents",
                table: "Incidents",
                type: "bigint",
                nullable: true);

            migrationBuilder.CreateIndex(
                name: "IX_Incidents_OwnerGitHubId_OpenedAt",
                schema: "incidents",
                table: "Incidents",
                columns: new[] { "OwnerGitHubId", "OpenedAt" },
                descending: new[] { false, true });
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropIndex(
                name: "IX_Incidents_OwnerGitHubId_OpenedAt",
                schema: "incidents",
                table: "Incidents");

            migrationBuilder.DropColumn(
                name: "OwnerGitHubId",
                schema: "incidents",
                table: "Incidents");
        }
    }
}
