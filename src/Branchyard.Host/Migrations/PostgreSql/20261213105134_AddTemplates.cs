using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Branchyard.Host.Migrations.PostgreSql
{
    /// <inheritdoc />
    public partial class AddTemplates : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "templates_templates",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    TenantId = table.Column<Guid>(type: "uuid", nullable: false),
                    Name = table.Column<string>(type: "character varying(100)", maxLength: 100, nullable: false),
                    NameKey = table.Column<string>(type: "character varying(100)", maxLength: 100, nullable: false),
                    Description = table.Column<string>(type: "character varying(1000)", maxLength: 1000, nullable: true),
                    Status = table.Column<string>(type: "character varying(50)", maxLength: 50, nullable: false),
                    CreatedAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    Version = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: false),
                    UpdatedAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_templates_templates", x => x.Id);
                    table.UniqueConstraint("AK_templates_templates_TenantId_Id", x => new { x.TenantId, x.Id });
                    table.CheckConstraint("ck_templates_templates_status", "\"Status\" in ('active','deactivated')");
                });

            migrationBuilder.CreateTable(
                name: "templates_host_names",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    TenantId = table.Column<Guid>(type: "uuid", nullable: false),
                    TemplateId = table.Column<Guid>(type: "uuid", nullable: false),
                    Name = table.Column<string>(type: "character varying(20)", maxLength: 20, nullable: false),
                    Position = table.Column<int>(type: "integer", nullable: false),
                    CreatedAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    UpdatedAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_templates_host_names", x => x.Id);
                    table.UniqueConstraint("AK_templates_host_names_TenantId_Id", x => new { x.TenantId, x.Id });
                    table.CheckConstraint("ck_templates_host_names_position", "\"Position\" >= 0");
                    table.ForeignKey(
                        name: "FK_templates_host_names_templates_templates_TenantId_TemplateId",
                        columns: x => new { x.TenantId, x.TemplateId },
                        principalTable: "templates_templates",
                        principalColumns: new[] { "TenantId", "Id" },
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateIndex(
                name: "IX_templates_host_names_TenantId",
                table: "templates_host_names",
                column: "TenantId");

            migrationBuilder.CreateIndex(
                name: "IX_templates_host_names_TenantId_Name",
                table: "templates_host_names",
                columns: new[] { "TenantId", "Name" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_templates_host_names_TenantId_TemplateId_Position",
                table: "templates_host_names",
                columns: new[] { "TenantId", "TemplateId", "Position" });

            migrationBuilder.CreateIndex(
                name: "IX_templates_templates_TenantId",
                table: "templates_templates",
                column: "TenantId");

            migrationBuilder.CreateIndex(
                name: "IX_templates_templates_TenantId_CreatedAt",
                table: "templates_templates",
                columns: new[] { "TenantId", "CreatedAt" });

            migrationBuilder.CreateIndex(
                name: "IX_templates_templates_TenantId_NameKey",
                table: "templates_templates",
                columns: new[] { "TenantId", "NameKey" },
                unique: true);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "templates_host_names");

            migrationBuilder.DropTable(
                name: "templates_templates");
        }
    }
}
