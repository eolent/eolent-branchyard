using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Branchyard.Host.Migrations.PostgreSql
{
    /// <inheritdoc />
    public partial class AddEnvironmentDatabase : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<string>(
                name: "DatabaseLogin",
                table: "environments_environments",
                type: "character varying(100)",
                maxLength: 100,
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "DatabaseName",
                table: "environments_environments",
                type: "character varying(100)",
                maxLength: 100,
                nullable: true);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropColumn(
                name: "DatabaseLogin",
                table: "environments_environments");

            migrationBuilder.DropColumn(
                name: "DatabaseName",
                table: "environments_environments");
        }
    }
}
