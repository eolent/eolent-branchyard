using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Branchyard.Host.Migrations.PostgreSql
{
    /// <inheritdoc />
    public partial class AddEngineCleaning : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AlterColumn<DateTimeOffset>(
                name: "RanAt",
                table: "environments_engine_reports",
                type: "timestamp with time zone",
                nullable: true,
                oldClrType: typeof(DateTimeOffset),
                oldType: "timestamp with time zone");

            migrationBuilder.AddColumn<string>(
                name: "DiskError",
                table: "environments_engine_reports",
                type: "character varying(4000)",
                maxLength: 4000,
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "DiskMount",
                table: "environments_engine_reports",
                type: "character varying(200)",
                maxLength: 200,
                nullable: true);

            migrationBuilder.AddColumn<double>(
                name: "DiskTotalGb",
                table: "environments_engine_reports",
                type: "double precision",
                nullable: true);

            migrationBuilder.AddColumn<double>(
                name: "DiskUsedGb",
                table: "environments_engine_reports",
                type: "double precision",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "PruneError",
                table: "environments_engine_reports",
                type: "character varying(4000)",
                maxLength: 4000,
                nullable: true);

            migrationBuilder.AddColumn<DateTimeOffset>(
                name: "PrunedAt",
                table: "environments_engine_reports",
                type: "timestamp with time zone",
                nullable: true);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropColumn(
                name: "DiskError",
                table: "environments_engine_reports");

            migrationBuilder.DropColumn(
                name: "DiskMount",
                table: "environments_engine_reports");

            migrationBuilder.DropColumn(
                name: "DiskTotalGb",
                table: "environments_engine_reports");

            migrationBuilder.DropColumn(
                name: "DiskUsedGb",
                table: "environments_engine_reports");

            migrationBuilder.DropColumn(
                name: "PruneError",
                table: "environments_engine_reports");

            migrationBuilder.DropColumn(
                name: "PrunedAt",
                table: "environments_engine_reports");

            // The column was nullable: a report that only the cleaning had made has no comparison time; give it the row's creation time so the old column can be required again.
            migrationBuilder.Sql("UPDATE environments_engine_reports SET \"RanAt\" = \"CreatedAt\" WHERE \"RanAt\" IS NULL;");

            migrationBuilder.AlterColumn<DateTimeOffset>(
                name: "RanAt",
                table: "environments_engine_reports",
                type: "timestamp with time zone",
                nullable: false,
                defaultValue: new DateTimeOffset(new DateTime(1, 1, 1, 0, 0, 0, 0, DateTimeKind.Unspecified), new TimeSpan(0, 0, 0, 0, 0)),
                oldClrType: typeof(DateTimeOffset),
                oldType: "timestamp with time zone",
                oldNullable: true);
        }
    }
}
