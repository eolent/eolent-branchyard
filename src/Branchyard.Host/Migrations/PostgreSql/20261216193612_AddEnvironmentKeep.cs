using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Branchyard.Host.Migrations.PostgreSql
{
    /// <inheritdoc />
    public partial class AddEnvironmentKeep : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<DateTimeOffset>(
                name: "KeptAt",
                table: "environments_environments",
                type: "timestamp with time zone",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "KeptBy",
                table: "environments_environments",
                type: "character varying(200)",
                maxLength: 200,
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "KeptReason",
                table: "environments_environments",
                type: "character varying(200)",
                maxLength: 200,
                nullable: true);

            migrationBuilder.AddColumn<DateTimeOffset>(
                name: "ReleasedAt",
                table: "environments_environments",
                type: "timestamp with time zone",
                nullable: true);

            migrationBuilder.AddCheckConstraint(
                name: "ck_environments_environments_kept",
                table: "environments_environments",
                sql: "(\"KeptAt\" is null and \"KeptBy\" is null and \"KeptReason\" is null) or (\"KeptAt\" is not null and \"KeptBy\" is not null and \"KeptReason\" is not null)");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropCheckConstraint(
                name: "ck_environments_environments_kept",
                table: "environments_environments");

            migrationBuilder.DropColumn(
                name: "KeptAt",
                table: "environments_environments");

            migrationBuilder.DropColumn(
                name: "KeptBy",
                table: "environments_environments");

            migrationBuilder.DropColumn(
                name: "KeptReason",
                table: "environments_environments");

            migrationBuilder.DropColumn(
                name: "ReleasedAt",
                table: "environments_environments");
        }
    }
}
