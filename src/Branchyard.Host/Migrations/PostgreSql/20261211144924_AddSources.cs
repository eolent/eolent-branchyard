using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Branchyard.Host.Migrations.PostgreSql
{
    /// <inheritdoc />
    public partial class AddSources : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "sources_sources",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    TenantId = table.Column<Guid>(type: "uuid", nullable: false),
                    Kind = table.Column<string>(type: "character varying(50)", maxLength: 50, nullable: false),
                    Name = table.Column<string>(type: "character varying(100)", maxLength: 100, nullable: false),
                    NameKey = table.Column<string>(type: "character varying(100)", maxLength: 100, nullable: false),
                    BaseUrl = table.Column<string>(type: "character varying(500)", maxLength: 500, nullable: false),
                    BaseUrlKey = table.Column<string>(type: "character varying(500)", maxLength: 500, nullable: false),
                    AuthScheme = table.Column<string>(type: "character varying(50)", maxLength: 50, nullable: false),
                    Username = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: true),
                    ServerVersion = table.Column<string>(type: "character varying(50)", maxLength: 50, nullable: true),
                    Password = table.Column<string>(type: "text", nullable: true),
                    CredentialSetAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    Status = table.Column<string>(type: "character varying(50)", maxLength: 50, nullable: false),
                    LastPolledAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    LastPollStatus = table.Column<string>(type: "character varying(50)", maxLength: 50, nullable: false),
                    LastPollError = table.Column<string>(type: "character varying(500)", maxLength: 500, nullable: true),
                    ConsecutiveFailures = table.Column<int>(type: "integer", nullable: false),
                    CreatedAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    Version = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: false),
                    UpdatedAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_sources_sources", x => x.Id);
                    table.UniqueConstraint("AK_sources_sources_TenantId_Id", x => new { x.TenantId, x.Id });
                    table.CheckConstraint("ck_sources_sources_auth_scheme", "\"AuthScheme\" in ('basic')");
                    table.CheckConstraint("ck_sources_sources_credential", "\"Status\" <> 'active' or \"Password\" is not null");
                    table.CheckConstraint("ck_sources_sources_failures", "\"ConsecutiveFailures\" >= 0");
                    table.CheckConstraint("ck_sources_sources_kind", "\"Kind\" in ('bitbucketServer')");
                    table.CheckConstraint("ck_sources_sources_poll_error", "\"LastPollError\" is null or \"LastPollStatus\" = 'failed'");
                    table.CheckConstraint("ck_sources_sources_poll_status", "\"LastPollStatus\" in ('never','ok','failed')");
                    table.CheckConstraint("ck_sources_sources_status", "\"Status\" in ('active','needsCredential','deactivated')");
                    table.CheckConstraint("ck_sources_sources_username", "(\"AuthScheme\" = 'basic' and \"Username\" is not null) or (\"AuthScheme\" <> 'basic' and \"Username\" is null)");
                });

            migrationBuilder.CreateTable(
                name: "sources_projects",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    TenantId = table.Column<Guid>(type: "uuid", nullable: false),
                    SourceId = table.Column<Guid>(type: "uuid", nullable: false),
                    HostKey = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: false),
                    RepoKey = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: false),
                    Name = table.Column<string>(type: "character varying(255)", maxLength: 255, nullable: false),
                    DefaultBranch = table.Column<string>(type: "character varying(255)", maxLength: 255, nullable: true),
                    CloneUrl = table.Column<string>(type: "character varying(500)", maxLength: 500, nullable: false),
                    WebUrl = table.Column<string>(type: "character varying(500)", maxLength: 500, nullable: true),
                    IsFollowed = table.Column<bool>(type: "boolean", nullable: false),
                    Status = table.Column<string>(type: "character varying(50)", maxLength: 50, nullable: false),
                    LastPolledAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    LastPollStatus = table.Column<string>(type: "character varying(50)", maxLength: 50, nullable: false),
                    LastPollError = table.Column<string>(type: "character varying(500)", maxLength: 500, nullable: true),
                    CreatedAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    Version = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: false),
                    UpdatedAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_sources_projects", x => x.Id);
                    table.UniqueConstraint("AK_sources_projects_TenantId_Id", x => new { x.TenantId, x.Id });
                    table.CheckConstraint("ck_sources_projects_followed", "\"Status\" = 'active' or not \"IsFollowed\"");
                    table.CheckConstraint("ck_sources_projects_poll_status", "\"LastPollStatus\" in ('never','ok','failed')");
                    table.CheckConstraint("ck_sources_projects_status", "\"Status\" in ('active','deactivated')");
                    table.ForeignKey(
                        name: "FK_sources_projects_sources_sources_TenantId_SourceId",
                        columns: x => new { x.TenantId, x.SourceId },
                        principalTable: "sources_sources",
                        principalColumns: new[] { "TenantId", "Id" },
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "sources_pull_requests",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    TenantId = table.Column<Guid>(type: "uuid", nullable: false),
                    ProjectId = table.Column<Guid>(type: "uuid", nullable: false),
                    Number = table.Column<int>(type: "integer", nullable: false),
                    Title = table.Column<string>(type: "character varying(500)", maxLength: 500, nullable: false),
                    AuthorName = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: true),
                    SourceBranch = table.Column<string>(type: "character varying(255)", maxLength: 255, nullable: false),
                    TargetBranch = table.Column<string>(type: "character varying(255)", maxLength: 255, nullable: false),
                    HeadCommit = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: false),
                    FromRepoKey = table.Column<string>(type: "character varying(401)", maxLength: 401, nullable: true),
                    IsFromFork = table.Column<bool>(type: "boolean", nullable: false),
                    State = table.Column<string>(type: "character varying(50)", maxLength: 50, nullable: false),
                    WebUrl = table.Column<string>(type: "character varying(500)", maxLength: 500, nullable: true),
                    OpenedAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    UpdatedAtHost = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    ClosedAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    FirstSeenAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    LastSeenAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    CreatedAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    Version = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: false),
                    UpdatedAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_sources_pull_requests", x => x.Id);
                    table.UniqueConstraint("AK_sources_pull_requests_TenantId_Id", x => new { x.TenantId, x.Id });
                    table.CheckConstraint("ck_sources_pull_requests_closed", "(\"State\" = 'open' and \"ClosedAt\" is null) or (\"State\" <> 'open' and \"ClosedAt\" is not null)");
                    table.CheckConstraint("ck_sources_pull_requests_fork", "\"FromRepoKey\" is not null or \"IsFromFork\"");
                    table.CheckConstraint("ck_sources_pull_requests_number", "\"Number\" > 0");
                    table.CheckConstraint("ck_sources_pull_requests_state", "\"State\" in ('open','merged','declined','gone')");
                    table.ForeignKey(
                        name: "FK_sources_pull_requests_sources_projects_TenantId_ProjectId",
                        columns: x => new { x.TenantId, x.ProjectId },
                        principalTable: "sources_projects",
                        principalColumns: new[] { "TenantId", "Id" },
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateIndex(
                name: "IX_sources_projects_TenantId",
                table: "sources_projects",
                column: "TenantId");

            migrationBuilder.CreateIndex(
                name: "IX_sources_projects_TenantId_CreatedAt",
                table: "sources_projects",
                columns: new[] { "TenantId", "CreatedAt" });

            migrationBuilder.CreateIndex(
                name: "IX_sources_projects_TenantId_HostKey_RepoKey",
                table: "sources_projects",
                columns: new[] { "TenantId", "HostKey", "RepoKey" });

            migrationBuilder.CreateIndex(
                name: "IX_sources_projects_TenantId_SourceId_HostKey_RepoKey",
                table: "sources_projects",
                columns: new[] { "TenantId", "SourceId", "HostKey", "RepoKey" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_sources_projects_TenantId_SourceId_IsFollowed",
                table: "sources_projects",
                columns: new[] { "TenantId", "SourceId", "IsFollowed" });

            migrationBuilder.CreateIndex(
                name: "IX_sources_pull_requests_TenantId",
                table: "sources_pull_requests",
                column: "TenantId");

            migrationBuilder.CreateIndex(
                name: "IX_sources_pull_requests_TenantId_ProjectId_Number",
                table: "sources_pull_requests",
                columns: new[] { "TenantId", "ProjectId", "Number" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_sources_pull_requests_TenantId_ProjectId_State",
                table: "sources_pull_requests",
                columns: new[] { "TenantId", "ProjectId", "State" });

            migrationBuilder.CreateIndex(
                name: "IX_sources_pull_requests_TenantId_State_UpdatedAtHost",
                table: "sources_pull_requests",
                columns: new[] { "TenantId", "State", "UpdatedAtHost" });

            migrationBuilder.CreateIndex(
                name: "IX_sources_sources_TenantId",
                table: "sources_sources",
                column: "TenantId");

            migrationBuilder.CreateIndex(
                name: "IX_sources_sources_TenantId_CreatedAt",
                table: "sources_sources",
                columns: new[] { "TenantId", "CreatedAt" });

            migrationBuilder.CreateIndex(
                name: "IX_sources_sources_TenantId_Kind_BaseUrlKey",
                table: "sources_sources",
                columns: new[] { "TenantId", "Kind", "BaseUrlKey" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_sources_sources_TenantId_NameKey",
                table: "sources_sources",
                columns: new[] { "TenantId", "NameKey" },
                unique: true);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "sources_pull_requests");

            migrationBuilder.DropTable(
                name: "sources_projects");

            migrationBuilder.DropTable(
                name: "sources_sources");
        }
    }
}
