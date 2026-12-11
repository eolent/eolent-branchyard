using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Branchyard.Host.Migrations.PostgreSql
{
    /// <inheritdoc />
    public partial class AddJobs : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "eolent_job_active",
                columns: table => new
                {
                    Job = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: false),
                    TenantKey = table.Column<Guid>(type: "uuid", nullable: false),
                    RunId = table.Column<Guid>(type: "uuid", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_eolent_job_active", x => new { x.Job, x.TenantKey });
                });

            migrationBuilder.CreateTable(
                name: "eolent_job_holidays",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    TenantId = table.Column<Guid>(type: "uuid", nullable: false),
                    Date = table.Column<DateOnly>(type: "date", nullable: false),
                    Calendar = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: false),
                    Kind = table.Column<string>(type: "character varying(16)", maxLength: 16, nullable: false),
                    CreatedAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_eolent_job_holidays", x => x.Id);
                });

            migrationBuilder.CreateTable(
                name: "eolent_job_runs",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    Job = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: false),
                    TenantKey = table.Column<Guid>(type: "uuid", nullable: false),
                    ScheduledAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    Trigger = table.Column<string>(type: "character varying(16)", maxLength: 16, nullable: false),
                    StartedByType = table.Column<string>(type: "character varying(16)", maxLength: 16, nullable: true),
                    StartedById = table.Column<Guid>(type: "uuid", nullable: true),
                    Status = table.Column<string>(type: "character varying(16)", maxLength: 16, nullable: false),
                    Attempt = table.Column<int>(type: "integer", nullable: false),
                    MaxAttempts = table.Column<int>(type: "integer", nullable: false),
                    StartedAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    FinishedAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    NextAttemptAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    HeartbeatAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    Owner = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: true),
                    Error = table.Column<string>(type: "character varying(1000)", maxLength: 1000, nullable: true),
                    Traceparent = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: true),
                    IdempotencyKey = table.Column<string>(type: "character varying(255)", maxLength: 255, nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_eolent_job_runs", x => x.Id);
                });

            migrationBuilder.CreateTable(
                name: "eolent_job_schedules",
                columns: table => new
                {
                    Job = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: false),
                    TenantKey = table.Column<Guid>(type: "uuid", nullable: false),
                    KnownSince = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    Cursor = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    Paused = table.Column<bool>(type: "boolean", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_eolent_job_schedules", x => new { x.Job, x.TenantKey });
                });

            migrationBuilder.CreateIndex(
                name: "IX_eolent_job_holidays_TenantId",
                table: "eolent_job_holidays",
                column: "TenantId");

            migrationBuilder.CreateIndex(
                name: "IX_eolent_job_holidays_TenantId_Calendar_Date",
                table: "eolent_job_holidays",
                columns: new[] { "TenantId", "Calendar", "Date" });

            migrationBuilder.CreateIndex(
                name: "IX_eolent_job_runs_FinishedAt",
                table: "eolent_job_runs",
                column: "FinishedAt");

            migrationBuilder.CreateIndex(
                name: "IX_eolent_job_runs_Status_NextAttemptAt",
                table: "eolent_job_runs",
                columns: new[] { "Status", "NextAttemptAt" });

            migrationBuilder.CreateIndex(
                name: "IX_eolent_job_runs_TenantKey_ScheduledAt",
                table: "eolent_job_runs",
                columns: new[] { "TenantKey", "ScheduledAt" });

            migrationBuilder.CreateIndex(
                name: "ux_eolent_job_runs_occurrence",
                table: "eolent_job_runs",
                columns: new[] { "Job", "TenantKey", "ScheduledAt" },
                unique: true);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "eolent_job_active");

            migrationBuilder.DropTable(
                name: "eolent_job_holidays");

            migrationBuilder.DropTable(
                name: "eolent_job_runs");

            migrationBuilder.DropTable(
                name: "eolent_job_schedules");
        }
    }
}
