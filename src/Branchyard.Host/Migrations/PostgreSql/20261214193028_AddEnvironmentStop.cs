using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Branchyard.Host.Migrations.PostgreSql
{
    /// <inheritdoc />
    public partial class AddEnvironmentStop : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropCheckConstraint(
                name: "ck_environments_environments_wanted",
                table: "environments_environments");

            migrationBuilder.DropCheckConstraint(
                name: "ck_environments_deployments_reason",
                table: "environments_deployments");

            migrationBuilder.AddColumn<DateTimeOffset>(
                name: "StoppedAt",
                table: "environments_environments",
                type: "timestamp with time zone",
                nullable: true);

            migrationBuilder.AddCheckConstraint(
                name: "ck_environments_environments_wanted",
                table: "environments_environments",
                sql: "\"WantedState\" in ('running','stopped','destroyed')");

            migrationBuilder.AddCheckConstraint(
                name: "ck_environments_deployments_reason",
                table: "environments_deployments",
                sql: "\"Reason\" in ('create','redeploy','start')");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            // Rows that only this build can write are converted before the old constraints come back, or the rollback aborts on them. A stopped environment becomes "running":
            // the old build never starts containers except for a queued deployment, it only observes them, so this starts nothing; a start becomes a redeploy.
            migrationBuilder.Sql("UPDATE environments_environments SET \"WantedState\" = 'running', \"StoppedAt\" = NULL WHERE \"WantedState\" = 'stopped'");
            migrationBuilder.Sql("UPDATE environments_deployments SET \"Reason\" = 'redeploy' WHERE \"Reason\" = 'start'");

            migrationBuilder.DropCheckConstraint(
                name: "ck_environments_environments_wanted",
                table: "environments_environments");

            migrationBuilder.DropCheckConstraint(
                name: "ck_environments_deployments_reason",
                table: "environments_deployments");

            migrationBuilder.DropColumn(
                name: "StoppedAt",
                table: "environments_environments");

            migrationBuilder.AddCheckConstraint(
                name: "ck_environments_environments_wanted",
                table: "environments_environments",
                sql: "\"WantedState\" in ('running','destroyed')");

            migrationBuilder.AddCheckConstraint(
                name: "ck_environments_deployments_reason",
                table: "environments_deployments",
                sql: "\"Reason\" in ('create','redeploy')");
        }
    }
}
