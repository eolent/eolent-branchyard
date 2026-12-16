using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Branchyard.Environments.Application;
using Branchyard.Environments.Domain;
using Eolent.Kernel.Data;
using Microsoft.EntityFrameworkCore;
using Environment = Branchyard.Environments.Domain.Environment;

namespace Branchyard.Environments.Infrastructure;

/// <summary>The tables of the module (ERD section 4). Every unique key and every foreign key inside the module includes the tenant; there is no foreign key to another module (ADR 0009).</summary>
public sealed class EnvironmentModel : IModuleModel
{
    /// <inheritdoc />
    public void Configure(ModelBuilder modelBuilder)
    {
        ArgumentNullException.ThrowIfNull(modelBuilder);
        modelBuilder.Entity<Environment>(e =>
        {
            e.ToTable("environments_environments", t =>
            {
                t.HasCheckConstraint("ck_environments_environments_wanted", "\"WantedState\" in ('running','stopped','destroyed')");
                t.HasCheckConstraint("ck_environments_environments_observed", "\"ObservedState\" in ('unknown','creating','running','degraded','stopped','failed','destroyed')");
                t.HasCheckConstraint("ck_environments_environments_destroyed", "\"DestroyedAt\" is null or \"WantedState\" = 'destroyed'");
                t.HasCheckConstraint("ck_environments_environments_kept", "(\"KeptAt\" is null and \"KeptBy\" is null and \"KeptReason\" is null) or (\"KeptAt\" is not null and \"KeptBy\" is not null and \"KeptReason\" is not null)");
            });
            e.HasKey(static x => x.Id);
            e.HasAlternateKey(static x => new { x.TenantId, x.Id });
            e.Property(static x => x.Id).ValueGeneratedNever();
            e.Property(static x => x.ExpiresAt).IsRequired();
            e.Property(static x => x.ExpiringNoticeFor);
            e.Property(static x => x.FollowNotice).HasMaxLength(EnvironmentLimits.FollowNotice);
            e.Property(static x => x.Name).HasMaxLength(EnvironmentLimits.Name).IsRequired();
            e.Property(static x => x.NameKey).HasMaxLength(EnvironmentLimits.Name).IsRequired();
            e.Property(static x => x.HostName).HasMaxLength(EnvironmentLimits.HostName).IsRequired();
            e.Property(static x => x.TemplateName).HasMaxLength(100).IsRequired();
            e.Property(static x => x.OwnerSubject).HasMaxLength(200).IsRequired();
            e.Property(static x => x.WantedState).HasMaxLength(20).IsRequired();
            e.Property(static x => x.ObservedState).HasMaxLength(20).IsRequired();
            e.Property(static x => x.ObservationNote).HasMaxLength(EnvironmentLimits.ObservationNote);
            e.Property(static x => x.DefinitionSnapshot).IsRequired();
            e.Property(static x => x.DefinitionDigest).HasMaxLength(64).IsRequired();
            e.Property(static x => x.EngineStackName).HasMaxLength(100).IsRequired();
            e.Property(static x => x.DatabaseName).HasMaxLength(100);
            e.Property(static x => x.DatabaseLogin).HasMaxLength(100);
            e.Property(static x => x.KeptBy).HasMaxLength(200);
            e.Property(static x => x.KeptReason).HasMaxLength(EnvironmentLimits.KeptReason);
            e.Ignore(static x => x.IsKept);
            e.Ignore(static x => x.IsLiving);

            // PRD E2: one name and one host name among the environments whose removal has not finished.
            e.HasIndex(static x => new { x.TenantId, x.NameKey }).IsUnique().HasFilter("\"DestroyedAt\" is null");
            e.HasIndex(static x => new { x.TenantId, x.HostName }).IsUnique().HasFilter("\"DestroyedAt\" is null");
            e.HasIndex(static x => new { x.TenantId, x.CreatedAt });
        });

        modelBuilder.Entity<EngineReport>(e =>
        {
            e.ToTable("environments_engine_reports");
            e.HasKey(static x => x.Id);
            e.Property(static x => x.Id).ValueGeneratedNever();
            e.Property(static x => x.EngineError).HasMaxLength(EnvironmentLimits.FailureSummary);
            e.Property(static x => x.PruneError).HasMaxLength(EnvironmentLimits.FailureSummary);
            e.Property(static x => x.DiskMount).HasMaxLength(200);
            e.Property(static x => x.DiskError).HasMaxLength(EnvironmentLimits.FailureSummary);
            e.Ignore(static x => x.DiskPercent);
            e.Ignore(static x => x.DiskWarning);
            e.Property(static x => x.OnlyInEngineJson).IsRequired();
            e.Property(static x => x.OnlyInRecordsJson).IsRequired();

            // PRD M1: the last report only, one row for the tenant.
            e.HasIndex(static x => x.TenantId).IsUnique();
        });
        modelBuilder.Entity<Deployment>(e =>
        {
            e.ToTable("environments_deployments", t =>
            {
                t.HasCheckConstraint("ck_environments_deployments_state", "\"State\" in ('queued','building','succeeded','failed','cancelled')");
                t.HasCheckConstraint("ck_environments_deployments_reason", "\"Reason\" in ('create','redeploy','start','follow')");
                t.HasCheckConstraint("ck_environments_deployments_waiting", "\"WaitingFor\" is null or (\"WaitingFor\" = 'capacity' and \"State\" = 'queued')");
                t.HasCheckConstraint("ck_environments_deployments_finished", "(\"FinishedAt\" is null) = (\"State\" in ('queued','building'))");
            });
            e.HasKey(static x => x.Id);
            e.HasAlternateKey(static x => new { x.TenantId, x.Id });
            e.Property(static x => x.Id).ValueGeneratedNever();
            e.Property(static x => x.Reason).HasMaxLength(20).IsRequired();
            e.Property(static x => x.WaitingFor).HasMaxLength(20);
            e.Property(static x => x.State).HasMaxLength(20).IsRequired();
            e.Property(static x => x.RequestedBySubject).HasMaxLength(200);
            e.Property(static x => x.FailureCode).HasMaxLength(100);
            e.Property(static x => x.FailureSummary).HasMaxLength(EnvironmentLimits.FailureSummary);
            e.Property(static x => x.LogTail).HasMaxLength(EnvironmentLimits.LogTail);
            e.Property(static x => x.EngineUpdateId).HasMaxLength(100);
            e.Property(static x => x.SlotsJson).IsRequired();
            e.Property(static x => x.ComposeDigest).HasMaxLength(64);
            e.HasOne<Environment>().WithMany().HasForeignKey(static x => new { x.TenantId, x.EnvironmentId }).HasPrincipalKey(static x => new { x.TenantId, x.Id }).OnDelete(DeleteBehavior.Restrict);
            e.HasIndex(static x => new { x.TenantId, x.EnvironmentId, x.Sequence }).IsUnique();

            // PRD D1: at most one deployment of an environment runs and at most one waits.
            e.HasIndex(static x => new { x.TenantId, x.EnvironmentId }).IsUnique().HasFilter("\"State\" = 'building'").HasDatabaseName("ix_environments_deployments_one_running");
            e.HasIndex(static x => new { x.TenantId, x.EnvironmentId }).IsUnique().HasFilter("\"State\" = 'queued'").HasDatabaseName("ix_environments_deployments_one_waiting");
            e.HasIndex(static x => new { x.TenantId, x.State, x.RequestedAt });
        });
    }
}

/// <summary>Reads and adds rows through the application's context: the tenant filter of the data layer decides what exists.</summary>
public sealed class EfEnvironmentStore : IEnvironmentStore
{
    private readonly EolentDbContext _context;

    /// <summary>Creates the store; it lives as long as the request.</summary>
    public EfEnvironmentStore(EolentDbContext context)
    {
        ArgumentNullException.ThrowIfNull(context);
        _context = context;
    }

    /// <inheritdoc />
    public Task<Environment?> GetAsync(Guid id, CancellationToken cancellationToken)
        => _context.Set<Environment>().SingleOrDefaultAsync(e => e.Id == id, cancellationToken);

    /// <inheritdoc />
    public async Task<IReadOnlyList<Environment>> GetManyAsync(IReadOnlyCollection<Guid> ids, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(ids);
        var wanted = ids.ToList();
        return await _context.Set<Environment>().AsNoTracking().Where(e => wanted.Contains(e.Id)).ToListAsync(cancellationToken).ConfigureAwait(false);
    }

    /// <inheritdoc />
    public async Task<IReadOnlyList<Environment>> SearchAsync(string text, int limit, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(text);

        // Lower case on both sides (a plain Contains is case-sensitive on PostgreSQL); ToLower() becomes lower() in SQL.
        var needle = text.ToLowerInvariant();
#pragma warning disable CA1304, CA1311, CA1862
        return await _context.Set<Environment>().AsNoTracking()
            .Where(e => e.Name.ToLower().Contains(needle))
            .OrderBy(static e => e.Name).ThenBy(static e => e.Id)
            .Take(limit)
            .ToListAsync(cancellationToken).ConfigureAwait(false);
#pragma warning restore CA1304, CA1311, CA1862
    }

    /// <inheritdoc />
    public async Task<EnvironmentPage> ListAsync(int limit, EnvironmentPosition? after, bool includeDestroyed, CancellationToken cancellationToken)
    {
        var items = _context.Set<Environment>().AsNoTracking();
        if (!includeDestroyed)
        {
            items = items.Where(static e => e.DestroyedAt == null);
        }

        if (after is not null)
        {
            var (at, id) = (after.CreatedAt, after.Id);
            items = items.Where(e => e.CreatedAt < at || (e.CreatedAt == at && e.Id.CompareTo(id) < 0));
        }

        var rows = await items.OrderByDescending(static e => e.CreatedAt).ThenByDescending(static e => e.Id).Take(limit + 1).ToListAsync(cancellationToken).ConfigureAwait(false);
        return new EnvironmentPage(rows.Take(limit).ToList(), rows.Count > limit);
    }

    /// <inheritdoc />
    public async Task<IReadOnlyList<Environment>> LivingAsync(CancellationToken cancellationToken)
        => await _context.Set<Environment>().Where(static e => e.DestroyedAt == null).OrderBy(static e => e.CreatedAt).ToListAsync(cancellationToken).ConfigureAwait(false);

    /// <inheritdoc />
    public async Task<IReadOnlyList<Deployment>> DeploymentsAsync(Guid environmentId, CancellationToken cancellationToken)
        => await _context.Set<Deployment>().Where(d => d.EnvironmentId == environmentId).OrderByDescending(static d => d.Sequence).ToListAsync(cancellationToken).ConfigureAwait(false);

    /// <inheritdoc />
    public async Task<IReadOnlyList<Deployment>> UnfinishedAsync(CancellationToken cancellationToken)
        => await _context.Set<Deployment>().Where(static d => d.State == DeploymentStates.Queued || d.State == DeploymentStates.Building).OrderBy(static d => d.RequestedAt).ThenBy(static d => d.Id).ToListAsync(cancellationToken).ConfigureAwait(false);

    /// <inheritdoc />
    public async Task<IReadOnlyList<Deployment>> WithLogTailFinishedBeforeAsync(DateTimeOffset cutoff, int limit, CancellationToken cancellationToken)
        => await _context.Set<Deployment>().Where(d => d.LogTail != null && d.FinishedAt != null && d.FinishedAt < cutoff).OrderBy(static d => d.FinishedAt).Take(limit).ToListAsync(cancellationToken).ConfigureAwait(false);

    /// <inheritdoc />
    public async Task<Deployment?> DeploymentAsync(Guid environmentId, Guid deploymentId, CancellationToken cancellationToken)
        => await _context.Set<Deployment>().SingleOrDefaultAsync(d => d.EnvironmentId == environmentId && d.Id == deploymentId, cancellationToken).ConfigureAwait(false);

    /// <inheritdoc />
    public Task<EngineReport?> EngineReportAsync(CancellationToken cancellationToken)
        => _context.Set<EngineReport>().SingleOrDefaultAsync(cancellationToken);

    /// <inheritdoc />
    public void Add(EngineReport entity)
    {
        ArgumentNullException.ThrowIfNull(entity);
        _context.Set<EngineReport>().Add(entity);
    }

    /// <inheritdoc />
    public void Add(Environment entity)
    {
        ArgumentNullException.ThrowIfNull(entity);
        _context.Set<Environment>().Add(entity);
    }

    /// <inheritdoc />
    public void Add(Deployment entity)
    {
        ArgumentNullException.ThrowIfNull(entity);
        _context.Set<Deployment>().Add(entity);
    }
}
