using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Branchyard.Host.Migrations.PostgreSql
{
    /// <inheritdoc />
    public partial class AddTemplateVersions : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "templates_versions",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    TenantId = table.Column<Guid>(type: "uuid", nullable: false),
                    TemplateId = table.Column<Guid>(type: "uuid", nullable: false),
                    State = table.Column<string>(type: "character varying(20)", maxLength: 20, nullable: false),
                    Number = table.Column<int>(type: "integer", nullable: true),
                    DefinitionText = table.Column<string>(type: "text", nullable: false),
                    DefinitionDigest = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: true),
                    DatabaseEngine = table.Column<string>(type: "character varying(20)", maxLength: 20, nullable: true),
                    DatabaseNamePattern = table.Column<string>(type: "character varying(100)", maxLength: 100, nullable: true),
                    ErrorCount = table.Column<int>(type: "integer", nullable: false),
                    PublishedAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    RetiredAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    CreatedAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    Version = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: false),
                    UpdatedAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_templates_versions", x => x.Id);
                    table.UniqueConstraint("AK_templates_versions_TenantId_Id", x => new { x.TenantId, x.Id });
                    table.CheckConstraint("ck_templates_versions_database", "\"State\" = 'draft' or \"DatabaseEngine\" is not null");
                    table.CheckConstraint("ck_templates_versions_errors", "\"State\" = 'draft' or \"ErrorCount\" = 0");
                    table.CheckConstraint("ck_templates_versions_frozen", "(\"State\" = 'draft' and \"Number\" is null and \"DefinitionDigest\" is null and \"PublishedAt\" is null) or (\"State\" <> 'draft' and \"Number\" is not null and \"DefinitionDigest\" is not null and \"PublishedAt\" is not null)");
                    table.CheckConstraint("ck_templates_versions_retired", "(\"State\" = 'retired') = (\"RetiredAt\" is not null)");
                    table.CheckConstraint("ck_templates_versions_state", "\"State\" in ('draft','published','retired')");
                    table.ForeignKey(
                        name: "FK_templates_versions_templates_templates_TenantId_TemplateId",
                        columns: x => new { x.TenantId, x.TemplateId },
                        principalTable: "templates_templates",
                        principalColumns: new[] { "TenantId", "Id" },
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "templates_components",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    TenantId = table.Column<Guid>(type: "uuid", nullable: false),
                    VersionId = table.Column<Guid>(type: "uuid", nullable: false),
                    Name = table.Column<string>(type: "character varying(30)", maxLength: 30, nullable: false),
                    Position = table.Column<int>(type: "integer", nullable: false),
                    Kind = table.Column<string>(type: "character varying(10)", maxLength: 10, nullable: false),
                    ProjectId = table.Column<Guid>(type: "uuid", nullable: true),
                    ProjectKey = table.Column<string>(type: "character varying(400)", maxLength: 400, nullable: true),
                    Image = table.Column<string>(type: "character varying(300)", maxLength: 300, nullable: true),
                    Dockerfile = table.Column<string>(type: "character varying(300)", maxLength: 300, nullable: true),
                    BuildContext = table.Column<string>(type: "character varying(300)", maxLength: 300, nullable: true),
                    Command = table.Column<string>(type: "character varying(1000)", maxLength: 1000, nullable: true),
                    Port = table.Column<int>(type: "integer", nullable: true),
                    IsExposed = table.Column<bool>(type: "boolean", nullable: false),
                    IsOneTime = table.Column<bool>(type: "boolean", nullable: false),
                    MemoryLimitMb = table.Column<int>(type: "integer", nullable: false),
                    CpuLimit = table.Column<decimal>(type: "numeric(4,2)", precision: 4, scale: 2, nullable: false),
                    CreatedAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    UpdatedAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_templates_components", x => x.Id);
                    table.UniqueConstraint("AK_templates_components_TenantId_Id", x => new { x.TenantId, x.Id });
                    table.CheckConstraint("ck_templates_components_exposed", "not \"IsExposed\" or (\"Port\" is not null and not \"IsOneTime\")");
                    table.CheckConstraint("ck_templates_components_kind", "\"Kind\" in ('build','image')");
                    table.CheckConstraint("ck_templates_components_position", "\"Position\" >= 0");
                    table.CheckConstraint("ck_templates_components_source", "(\"Kind\" = 'build') = (\"ProjectKey\" is not null) and (\"Kind\" = 'image') = (\"Image\" is not null)");
                    table.ForeignKey(
                        name: "FK_templates_components_templates_versions_TenantId_VersionId",
                        columns: x => new { x.TenantId, x.VersionId },
                        principalTable: "templates_versions",
                        principalColumns: new[] { "TenantId", "Id" },
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateTable(
                name: "templates_component_settings",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    TenantId = table.Column<Guid>(type: "uuid", nullable: false),
                    ComponentId = table.Column<Guid>(type: "uuid", nullable: false),
                    Name = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: false),
                    ValueTemplate = table.Column<string>(type: "character varying(2000)", maxLength: 2000, nullable: false),
                    Position = table.Column<int>(type: "integer", nullable: false),
                    CreatedAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    UpdatedAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_templates_component_settings", x => x.Id);
                    table.ForeignKey(
                        name: "FK_templates_component_settings_templates_components_TenantId_~",
                        columns: x => new { x.TenantId, x.ComponentId },
                        principalTable: "templates_components",
                        principalColumns: new[] { "TenantId", "Id" },
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateTable(
                name: "templates_component_waits",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    TenantId = table.Column<Guid>(type: "uuid", nullable: false),
                    ComponentId = table.Column<Guid>(type: "uuid", nullable: false),
                    WaitsForId = table.Column<Guid>(type: "uuid", nullable: false),
                    CreatedAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    UpdatedAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_templates_component_waits", x => x.Id);
                    table.CheckConstraint("ck_templates_component_waits_self", "\"ComponentId\" <> \"WaitsForId\"");
                    table.ForeignKey(
                        name: "FK_templates_component_waits_templates_components_TenantId_Com~",
                        columns: x => new { x.TenantId, x.ComponentId },
                        principalTable: "templates_components",
                        principalColumns: new[] { "TenantId", "Id" },
                        onDelete: ReferentialAction.Cascade);
                    table.ForeignKey(
                        name: "FK_templates_component_waits_templates_components_TenantId_Wai~",
                        columns: x => new { x.TenantId, x.WaitsForId },
                        principalTable: "templates_components",
                        principalColumns: new[] { "TenantId", "Id" },
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateIndex(
                name: "IX_templates_component_settings_TenantId",
                table: "templates_component_settings",
                column: "TenantId");

            migrationBuilder.CreateIndex(
                name: "IX_templates_component_settings_TenantId_ComponentId_Name",
                table: "templates_component_settings",
                columns: new[] { "TenantId", "ComponentId", "Name" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_templates_component_waits_TenantId",
                table: "templates_component_waits",
                column: "TenantId");

            migrationBuilder.CreateIndex(
                name: "IX_templates_component_waits_TenantId_ComponentId_WaitsForId",
                table: "templates_component_waits",
                columns: new[] { "TenantId", "ComponentId", "WaitsForId" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_templates_component_waits_TenantId_WaitsForId",
                table: "templates_component_waits",
                columns: new[] { "TenantId", "WaitsForId" });

            migrationBuilder.CreateIndex(
                name: "IX_templates_components_TenantId",
                table: "templates_components",
                column: "TenantId");

            migrationBuilder.CreateIndex(
                name: "IX_templates_components_TenantId_ProjectId",
                table: "templates_components",
                columns: new[] { "TenantId", "ProjectId" });

            migrationBuilder.CreateIndex(
                name: "IX_templates_components_TenantId_VersionId_Name",
                table: "templates_components",
                columns: new[] { "TenantId", "VersionId", "Name" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_templates_versions_TenantId",
                table: "templates_versions",
                column: "TenantId");

            migrationBuilder.CreateIndex(
                name: "ux_templates_versions_draft",
                table: "templates_versions",
                columns: new[] { "TenantId", "TemplateId" },
                unique: true,
                filter: "\"State\" = 'draft'");

            migrationBuilder.CreateIndex(
                name: "ux_templates_versions_number",
                table: "templates_versions",
                columns: new[] { "TenantId", "TemplateId", "Number" },
                unique: true,
                filter: "\"Number\" is not null");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "templates_component_settings");

            migrationBuilder.DropTable(
                name: "templates_component_waits");

            migrationBuilder.DropTable(
                name: "templates_components");

            migrationBuilder.DropTable(
                name: "templates_versions");
        }
    }
}
