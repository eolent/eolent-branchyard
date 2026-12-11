using System;
using Branchyard.Sources.Application;
using Branchyard.Sources.Domain;
using Eolent.Kernel.Data;
using Microsoft.EntityFrameworkCore;

namespace Branchyard.Sources.Infrastructure;

/// <summary>
/// The tables of the module (ERD sections 2 and 3). Every unique key and every foreign key inside the module includes the tenant; there is no foreign key to another module (ADR 0009). The rules the database
/// can enforce are check constraints; the rules it cannot (the contents of <c>lastPollError</c>) are the application's, as the ERD says.
/// </summary>
public sealed class SourcesModel : IModuleModel
{
    /// <inheritdoc />
    public void Configure(ModelBuilder modelBuilder)
    {
        ArgumentNullException.ThrowIfNull(modelBuilder);

        modelBuilder.Entity<Source>(e =>
        {
            e.ToTable("sources_sources", t =>
            {
                t.HasCheckConstraint("ck_sources_sources_kind", "\"Kind\" in ('bitbucketServer')");
                t.HasCheckConstraint("ck_sources_sources_auth_scheme", "\"AuthScheme\" in ('basic')");
                t.HasCheckConstraint("ck_sources_sources_status", "\"Status\" in ('active','needsCredential','deactivated')");
                t.HasCheckConstraint("ck_sources_sources_poll_status", "\"LastPollStatus\" in ('never','ok','failed')");
                t.HasCheckConstraint("ck_sources_sources_username", "(\"AuthScheme\" = 'basic' and \"Username\" is not null) or (\"AuthScheme\" <> 'basic' and \"Username\" is null)");
                t.HasCheckConstraint("ck_sources_sources_poll_error", "\"LastPollError\" is null or \"LastPollStatus\" = 'failed'");
                t.HasCheckConstraint("ck_sources_sources_failures", "\"ConsecutiveFailures\" >= 0");
                t.HasCheckConstraint("ck_sources_sources_credential", "\"Status\" <> 'active' or \"Password\" is not null");
            });
            e.HasKey(static x => x.Id);
            e.HasAlternateKey(static x => new { x.TenantId, x.Id });
            e.Property(static x => x.Id).ValueGeneratedNever();
            e.Property(static x => x.Kind).HasMaxLength(SourceLimits.Code).IsRequired();
            e.Property(static x => x.Name).HasMaxLength(SourceLimits.Name).IsRequired();
            e.Property(static x => x.NameKey).HasMaxLength(SourceLimits.Name).IsRequired();
            e.Property(static x => x.BaseUrl).HasMaxLength(SourceLimits.BaseUrl).IsRequired();
            e.Property(static x => x.BaseUrlKey).HasMaxLength(SourceLimits.BaseUrl).IsRequired();
            e.Property(static x => x.AuthScheme).HasMaxLength(SourceLimits.Code).IsRequired();
            e.Property(static x => x.Username).HasMaxLength(SourceLimits.Username);
            e.Property(static x => x.ServerVersion).HasMaxLength(SourceLimits.Code);
            e.Property(static x => x.Password); // The protected text (ADR 0026), the ERD's credentialEncrypted.
            e.Property(static x => x.Status).HasMaxLength(SourceLimits.Code).IsRequired();
            e.Property(static x => x.LastPollStatus).HasMaxLength(SourceLimits.Code).IsRequired();
            e.Property(static x => x.LastPollError).HasMaxLength(SourceLimits.PollError);
            e.Ignore(static x => x.HasCredential);
            e.Ignore(static x => x.IsPollable);
            e.HasIndex(static x => new { x.TenantId, x.NameKey }).IsUnique();
            e.HasIndex(static x => new { x.TenantId, x.Kind, x.BaseUrlKey }).IsUnique();
            e.HasIndex(static x => new { x.TenantId, x.CreatedAt });
        });

        modelBuilder.Entity<Project>(e =>
        {
            e.ToTable("sources_projects", t =>
            {
                t.HasCheckConstraint("ck_sources_projects_status", "\"Status\" in ('active','deactivated')");
                t.HasCheckConstraint("ck_sources_projects_poll_status", "\"LastPollStatus\" in ('never','ok','failed')");
                t.HasCheckConstraint("ck_sources_projects_followed", "\"Status\" = 'active' or not \"IsFollowed\"");
            });
            e.HasKey(static x => x.Id);
            e.HasAlternateKey(static x => new { x.TenantId, x.Id });
            e.Property(static x => x.Id).ValueGeneratedNever();
            e.Property(static x => x.HostKey).HasMaxLength(200).IsRequired();
            e.Property(static x => x.RepoKey).HasMaxLength(200).IsRequired();
            e.Property(static x => x.Name).HasMaxLength(255).IsRequired();
            e.Property(static x => x.DefaultBranch).HasMaxLength(255);
            e.Property(static x => x.CloneUrl).HasMaxLength(500).IsRequired();
            e.Property(static x => x.WebUrl).HasMaxLength(500);
            e.Property(static x => x.Status).HasMaxLength(SourceLimits.Code).IsRequired();
            e.Property(static x => x.LastPollStatus).HasMaxLength(SourceLimits.Code).IsRequired();
            e.Property(static x => x.LastPollError).HasMaxLength(SourceLimits.PollError);
            e.Ignore(static x => x.IsActive);
            e.Ignore(static x => x.FullKey);
            e.HasOne<Source>().WithMany().HasForeignKey(static x => new { x.TenantId, x.SourceId }).HasPrincipalKey(static s => new { s.TenantId, s.Id }).OnDelete(DeleteBehavior.Restrict);
            e.HasIndex(static x => new { x.TenantId, x.SourceId, x.HostKey, x.RepoKey }).IsUnique();
            e.HasIndex(static x => new { x.TenantId, x.HostKey, x.RepoKey });
            e.HasIndex(static x => new { x.TenantId, x.SourceId, x.IsFollowed });
            e.HasIndex(static x => new { x.TenantId, x.CreatedAt });
        });

        modelBuilder.Entity<PullRequest>(e =>
        {
            e.ToTable("sources_pull_requests", t =>
            {
                t.HasCheckConstraint("ck_sources_pull_requests_state", "\"State\" in ('open','merged','declined','gone')");
                t.HasCheckConstraint("ck_sources_pull_requests_fork", "\"FromRepoKey\" is not null or \"IsFromFork\"");
                t.HasCheckConstraint("ck_sources_pull_requests_closed", "(\"State\" = 'open' and \"ClosedAt\" is null) or (\"State\" <> 'open' and \"ClosedAt\" is not null)");
                t.HasCheckConstraint("ck_sources_pull_requests_number", "\"Number\" > 0");
            });
            e.HasKey(static x => x.Id);
            e.HasAlternateKey(static x => new { x.TenantId, x.Id });
            e.Property(static x => x.Id).ValueGeneratedNever();
            e.Property(static x => x.Title).HasMaxLength(500).IsRequired();
            e.Property(static x => x.AuthorName).HasMaxLength(200);
            e.Property(static x => x.SourceBranch).HasMaxLength(255).IsRequired();
            e.Property(static x => x.TargetBranch).HasMaxLength(255).IsRequired();
            e.Property(static x => x.HeadCommit).HasMaxLength(64).IsRequired();
            e.Property(static x => x.FromRepoKey).HasMaxLength(401);
            e.Property(static x => x.State).HasMaxLength(SourceLimits.Code).IsRequired();
            e.Property(static x => x.WebUrl).HasMaxLength(500);
            e.HasOne<Project>().WithMany().HasForeignKey(static x => new { x.TenantId, x.ProjectId }).HasPrincipalKey(static p => new { p.TenantId, p.Id }).OnDelete(DeleteBehavior.Restrict);
            e.HasIndex(static x => new { x.TenantId, x.ProjectId, x.Number }).IsUnique();
            e.HasIndex(static x => new { x.TenantId, x.State, x.UpdatedAtHost });
            e.HasIndex(static x => new { x.TenantId, x.ProjectId, x.State });
        });
    }
}
