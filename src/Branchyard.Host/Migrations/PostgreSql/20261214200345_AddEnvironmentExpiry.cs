using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Branchyard.Host.Migrations.PostgreSql
{
    /// <inheritdoc />
    public partial class AddEnvironmentExpiry : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<DateTimeOffset>(
                name: "ExpiresAt",
                table: "environments_environments",
                type: "timestamp with time zone",
                nullable: false,
                defaultValue: new DateTimeOffset(new DateTime(1, 1, 1, 0, 0, 0, 0, DateTimeKind.Unspecified), new TimeSpan(0, 0, 0, 0, 0)));

            // The environments that exist already get the default life from now (three workdays, the default of Environments.DefaultExpiryWorkdays, counted as a new environment's is), not the year 1 of the
            // column default (which would stop them all at the next run). A migration cannot read the settings, so an installation that changed the default can extend them afterwards.
            var expires = Branchyard.Environments.Domain.Workdays.Add(DateTimeOffset.UtcNow, 3).ToString("O", System.Globalization.CultureInfo.InvariantCulture);
            migrationBuilder.Sql($"UPDATE environments_environments SET \"ExpiresAt\" = '{expires}'");

            // Stopped environments were kept indefinitely before the grace period existed: its countdown starts at the upgrade for them, or the first worker run would destroy every one that was stopped
            // more than three workdays ago, with its database.
            var upgraded = DateTimeOffset.UtcNow.ToString("O", System.Globalization.CultureInfo.InvariantCulture);
            migrationBuilder.Sql($"UPDATE environments_environments SET \"StoppedAt\" = '{upgraded}' WHERE \"WantedState\" = 'stopped'");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropColumn(
                name: "ExpiresAt",
                table: "environments_environments");
        }
    }
}
