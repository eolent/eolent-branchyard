using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Branchyard.Host.Migrations.PostgreSql
{
    /// <inheritdoc />
    public partial class AddEnvironments : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "environments_environments",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    TenantId = table.Column<Guid>(type: "uuid", nullable: false),
                    Name = table.Column<string>(type: "character varying(100)", maxLength: 100, nullable: false),
                    NameKey = table.Column<string>(type: "character varying(100)", maxLength: 100, nullable: false),
                    HostName = table.Column<string>(type: "character varying(20)", maxLength: 20, nullable: false),
                    TemplateId = table.Column<Guid>(type: "uuid", nullable: false),
                    TemplateVersionId = table.Column<Guid>(type: "uuid", nullable: false),
                    TemplateName = table.Column<string>(type: "character varying(100)", maxLength: 100, nullable: false),
                    TemplateVersionNumber = table.Column<int>(type: "integer", nullable: false),
                    OwnerSubject = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: false),
                    WantedState = table.Column<string>(type: "character varying(20)", maxLength: 20, nullable: false),
                    ObservedState = table.Column<string>(type: "character varying(20)", maxLength: 20, nullable: false),
                    ObservedAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    ObservationNote = table.Column<string>(type: "character varying(500)", maxLength: 500, nullable: true),
                    DefinitionSnapshot = table.Column<string>(type: "text", nullable: false),
                    DefinitionDigest = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: false),
                    EngineStackName = table.Column<string>(type: "character varying(100)", maxLength: 100, nullable: false),
                    ProtectedSecret = table.Column<string>(type: "text", nullable: true),
                    DestroyedAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    CreatedAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    Version = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: false),
                    UpdatedAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_environments_environments", x => x.Id);
                    table.UniqueConstraint("AK_environments_environments_TenantId_Id", x => new { x.TenantId, x.Id });
                    table.CheckConstraint("ck_environments_environments_destroyed", "\"DestroyedAt\" is null or \"WantedState\" = 'destroyed'");
                    table.CheckConstraint("ck_environments_environments_observed", "\"ObservedState\" in ('unknown','creating','running','degraded','stopped','failed','destroyed')");
                    table.CheckConstraint("ck_environments_environments_wanted", "\"WantedState\" in ('running','destroyed')");
                });

            migrationBuilder.CreateTable(
                name: "environments_deployments",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    TenantId = table.Column<Guid>(type: "uuid", nullable: false),
                    EnvironmentId = table.Column<Guid>(type: "uuid", nullable: false),
                    Sequence = table.Column<int>(type: "integer", nullable: false),
                    Reason = table.Column<string>(type: "character varying(20)", maxLength: 20, nullable: false),
                    RequestedBySubject = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: true),
                    State = table.Column<string>(type: "character varying(20)", maxLength: 20, nullable: false),
                    RequestedAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    StartedAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    FinishedAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    FailureCode = table.Column<string>(type: "character varying(100)", maxLength: 100, nullable: true),
                    FailureSummary = table.Column<string>(type: "character varying(4000)", maxLength: 4000, nullable: true),
                    EngineUpdateId = table.Column<string>(type: "character varying(100)", maxLength: 100, nullable: true),
                    SlotsJson = table.Column<string>(type: "text", nullable: false),
                    ComposeText = table.Column<string>(type: "text", nullable: true),
                    ComposeDigest = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: true),
                    CreatedAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    Version = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: false),
                    UpdatedAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_environments_deployments", x => x.Id);
                    table.UniqueConstraint("AK_environments_deployments_TenantId_Id", x => new { x.TenantId, x.Id });
                    table.CheckConstraint("ck_environments_deployments_finished", "(\"FinishedAt\" is null) = (\"State\" in ('queued','building'))");
                    table.CheckConstraint("ck_environments_deployments_reason", "\"Reason\" in ('create','redeploy')");
                    table.CheckConstraint("ck_environments_deployments_state", "\"State\" in ('queued','building','succeeded','failed','cancelled')");
                    table.ForeignKey(
                        name: "FK_environments_deployments_environments_environments_TenantId~",
                        columns: x => new { x.TenantId, x.EnvironmentId },
                        principalTable: "environments_environments",
                        principalColumns: new[] { "TenantId", "Id" },
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateIndex(
                name: "ix_environments_deployments_one_waiting",
                table: "environments_deployments",
                columns: new[] { "TenantId", "EnvironmentId" },
                unique: true,
                filter: "\"State\" = 'queued'");

            migrationBuilder.CreateIndex(
                name: "IX_environments_deployments_TenantId",
                table: "environments_deployments",
                column: "TenantId");

            migrationBuilder.CreateIndex(
                name: "IX_environments_deployments_TenantId_EnvironmentId_Sequence",
                table: "environments_deployments",
                columns: new[] { "TenantId", "EnvironmentId", "Sequence" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_environments_deployments_TenantId_State_RequestedAt",
                table: "environments_deployments",
                columns: new[] { "TenantId", "State", "RequestedAt" });

            migrationBuilder.CreateIndex(
                name: "IX_environments_environments_TenantId",
                table: "environments_environments",
                column: "TenantId");

            migrationBuilder.CreateIndex(
                name: "IX_environments_environments_TenantId_CreatedAt",
                table: "environments_environments",
                columns: new[] { "TenantId", "CreatedAt" });

            migrationBuilder.CreateIndex(
                name: "IX_environments_environments_TenantId_HostName",
                table: "environments_environments",
                columns: new[] { "TenantId", "HostName" },
                unique: true,
                filter: "\"DestroyedAt\" is null");

            migrationBuilder.CreateIndex(
                name: "IX_environments_environments_TenantId_NameKey",
                table: "environments_environments",
                columns: new[] { "TenantId", "NameKey" },
                unique: true,
                filter: "\"DestroyedAt\" is null");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "environments_deployments");

            migrationBuilder.DropTable(
                name: "environments_environments");
        }
    }
}
