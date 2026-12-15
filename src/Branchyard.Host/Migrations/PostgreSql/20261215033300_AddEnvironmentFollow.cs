using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Branchyard.Host.Migrations.PostgreSql
{
    /// <inheritdoc />
    public partial class AddEnvironmentFollow : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropCheckConstraint(
                name: "ck_environments_deployments_reason",
                table: "environments_deployments");

            migrationBuilder.AddColumn<string>(
                name: "FollowNotice",
                table: "environments_environments",
                type: "character varying(200)",
                maxLength: 200,
                nullable: true);

            migrationBuilder.AddCheckConstraint(
                name: "ck_environments_deployments_reason",
                table: "environments_deployments",
                sql: "\"Reason\" in ('create','redeploy','start','follow')");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropCheckConstraint(
                name: "ck_environments_deployments_reason",
                table: "environments_deployments");

            migrationBuilder.DropColumn(
                name: "FollowNotice",
                table: "environments_environments");

            // The previous build does not know the reason "follow": a deployment the system requested for a moved pull request is a redeploy to it, and the old constraint would refuse the rows.
            migrationBuilder.Sql("UPDATE environments_deployments SET \"Reason\" = 'redeploy' WHERE \"Reason\" = 'follow'");

            migrationBuilder.AddCheckConstraint(
                name: "ck_environments_deployments_reason",
                table: "environments_deployments",
                sql: "\"Reason\" in ('create','redeploy','start')");
        }
    }
}
