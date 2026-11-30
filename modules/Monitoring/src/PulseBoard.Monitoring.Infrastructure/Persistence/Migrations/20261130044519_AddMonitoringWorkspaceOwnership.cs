using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace PulseBoard.Monitoring.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class AddMonitoringWorkspaceOwnership : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<long>(
                name: "OwnerGitHubId",
                schema: "monitoring",
                table: "Checks",
                type: "bigint",
                nullable: true);

            migrationBuilder.AddColumn<long>(
                name: "OwnerGitHubId",
                schema: "monitoring",
                table: "CheckResults",
                type: "bigint",
                nullable: true);

            migrationBuilder.CreateIndex(
                name: "IX_Checks_OwnerGitHubId",
                schema: "monitoring",
                table: "Checks",
                column: "OwnerGitHubId");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropIndex(
                name: "IX_Checks_OwnerGitHubId",
                schema: "monitoring",
                table: "Checks");

            migrationBuilder.DropColumn(
                name: "OwnerGitHubId",
                schema: "monitoring",
                table: "Checks");

            migrationBuilder.DropColumn(
                name: "OwnerGitHubId",
                schema: "monitoring",
                table: "CheckResults");
        }
    }
}
