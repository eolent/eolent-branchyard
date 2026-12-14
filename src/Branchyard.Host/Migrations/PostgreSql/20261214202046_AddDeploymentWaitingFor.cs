using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Branchyard.Host.Migrations.PostgreSql
{
    /// <inheritdoc />
    public partial class AddDeploymentWaitingFor : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<string>(
                name: "WaitingFor",
                table: "environments_deployments",
                type: "character varying(20)",
                maxLength: 20,
                nullable: true);

            migrationBuilder.AddCheckConstraint(
                name: "ck_environments_deployments_waiting",
                table: "environments_deployments",
                sql: "\"WaitingFor\" is null or (\"WaitingFor\" = 'capacity' and \"State\" = 'queued')");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropCheckConstraint(
                name: "ck_environments_deployments_waiting",
                table: "environments_deployments");

            migrationBuilder.DropColumn(
                name: "WaitingFor",
                table: "environments_deployments");
        }
    }
}
