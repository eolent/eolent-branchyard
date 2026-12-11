using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Branchyard.Sources.Application;
using Branchyard.Sources.Domain;
using Eolent.Kernel.Data;
using Microsoft.EntityFrameworkCore;

namespace Branchyard.Sources.Infrastructure;

/// <summary>Sources through the application's context: the tenant filter of the data layer decides what exists.</summary>
public sealed class EfSourceStore : ISourceStore
{
    private readonly EolentDbContext _context;

    /// <summary>Creates the store; it lives as long as the request.</summary>
    public EfSourceStore(EolentDbContext context)
    {
        ArgumentNullException.ThrowIfNull(context);
        _context = context;
    }

    /// <inheritdoc />
    public Task<Source?> GetAsync(Guid id, CancellationToken cancellationToken) => _context.Set<Source>().SingleOrDefaultAsync(e => e.Id == id, cancellationToken);

    /// <inheritdoc />
    public async Task<IReadOnlyList<Source>> GetManyAsync(IReadOnlyCollection<Guid> ids, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(ids);
        var wanted = ids.ToList();
        return await _context.Set<Source>().AsNoTracking().Where(e => wanted.Contains(e.Id)).ToListAsync(cancellationToken).ConfigureAwait(false);
    }

    /// <inheritdoc />
    public Task<Source?> FindByNameKeyAsync(string nameKey, Guid? exceptId, CancellationToken cancellationToken)
        => _context.Set<Source>().AsNoTracking().Where(e => e.NameKey == nameKey && (exceptId == null || e.Id != exceptId)).FirstOrDefaultAsync(cancellationToken);

    /// <inheritdoc />
    public Task<Source?> FindByAddressKeyAsync(string kind, string baseUrlKey, Guid? exceptId, CancellationToken cancellationToken)
        => _context.Set<Source>().AsNoTracking().Where(e => e.Kind == kind && e.BaseUrlKey == baseUrlKey && (exceptId == null || e.Id != exceptId)).FirstOrDefaultAsync(cancellationToken);

    /// <inheritdoc />
    public async Task<Page<Source>> ListAsync(int limit, ListPosition? after, CancellationToken cancellationToken)
    {
        var items = _context.Set<Source>().AsNoTracking();
        if (after is not null)
        {
            var (at, id) = (after.SortKey, after.Id);
            items = items.Where(e => e.CreatedAt < at || (e.CreatedAt == at && e.Id.CompareTo(id) < 0));
        }

        var rows = await items.OrderByDescending(static e => e.CreatedAt).ThenByDescending(static e => e.Id).Take(limit + 1).ToListAsync(cancellationToken).ConfigureAwait(false);
        return new Page<Source>(rows.Take(limit).ToList(), rows.Count > limit);
    }

    /// <inheritdoc />
    public async Task<IReadOnlyList<Guid>> ListPollableIdsAsync(CancellationToken cancellationToken)
        => await _context.Set<Source>().AsNoTracking().Where(e => e.Status == SourceStatus.Active && e.Password != null).OrderBy(e => e.LastPolledAt == null ? 0 : 1).ThenBy(e => e.LastPolledAt).ThenBy(e => e.Id).Select(e => e.Id).ToListAsync(cancellationToken).ConfigureAwait(false);

    /// <inheritdoc />
    public Task<int> CountAsync(CancellationToken cancellationToken) => _context.Set<Source>().CountAsync(cancellationToken);

    /// <inheritdoc />
    public void Add(Source source)
    {
        ArgumentNullException.ThrowIfNull(source);
        _context.Set<Source>().Add(source);
    }
}

/// <summary>Projects through the application's context.</summary>
public sealed class EfProjectStore : IProjectStore
{
    private readonly EolentDbContext _context;

    /// <summary>Creates the store.</summary>
    public EfProjectStore(EolentDbContext context)
    {
        ArgumentNullException.ThrowIfNull(context);
        _context = context;
    }

    /// <inheritdoc />
    public Task<Project?> GetAsync(Guid id, CancellationToken cancellationToken) => _context.Set<Project>().SingleOrDefaultAsync(e => e.Id == id, cancellationToken);

    /// <inheritdoc />
    public async Task<IReadOnlyList<Project>> GetManyAsync(IReadOnlyCollection<Guid> ids, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(ids);
        var wanted = ids.ToList();
        return await _context.Set<Project>().AsNoTracking().Where(e => wanted.Contains(e.Id)).ToListAsync(cancellationToken).ConfigureAwait(false);
    }

    /// <inheritdoc />
    public Task<Project?> FindAsync(Guid sourceId, string hostKey, string repoKey, CancellationToken cancellationToken)
        => _context.Set<Project>().AsNoTracking().Where(e => e.SourceId == sourceId && e.HostKey == hostKey && e.RepoKey == repoKey).FirstOrDefaultAsync(cancellationToken);

    /// <inheritdoc />
    public async Task<IReadOnlyList<Project>> FindByKeysAsync(string hostKey, string repoKey, int limit, CancellationToken cancellationToken)
        => await _context.Set<Project>().AsNoTracking().Where(e => e.HostKey == hostKey && e.RepoKey == repoKey).OrderBy(static e => e.Id).Take(limit).ToListAsync(cancellationToken).ConfigureAwait(false);

    /// <inheritdoc />
    public async Task<IReadOnlyList<Project>> SearchAsync(string text, int limit, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(text);
        var needle = text.ToLowerInvariant();

        // ToLower() on the column becomes lower() in SQL, on PostgreSQL as on SQL Server; ToLowerInvariant() and the Contains overloads with a culture are not translated.
#pragma warning disable CA1304, CA1311, CA1862
        return await _context.Set<Project>().AsNoTracking()
            .Where(e => e.Name.ToLower().Contains(needle) || e.HostKey.Contains(needle) || e.RepoKey.Contains(needle))
            .OrderBy(static e => e.Name).ThenBy(static e => e.Id)
            .Take(limit)
            .ToListAsync(cancellationToken).ConfigureAwait(false);
#pragma warning restore CA1304, CA1311, CA1862
    }

    /// <inheritdoc />
    public async Task<Page<Project>> ListAsync(int limit, ListPosition? after, ProjectFilter filter, CancellationToken cancellationToken)
    {
        var items = Filtered(_context.Set<Project>().AsNoTracking(), filter);
        if (after is not null)
        {
            var (at, id) = (after.SortKey, after.Id);
            items = items.Where(e => e.CreatedAt < at || (e.CreatedAt == at && e.Id.CompareTo(id) < 0));
        }

        var rows = await items.OrderByDescending(static e => e.CreatedAt).ThenByDescending(static e => e.Id).Take(limit + 1).ToListAsync(cancellationToken).ConfigureAwait(false);
        return new Page<Project>(rows.Take(limit).ToList(), rows.Count > limit);
    }

    /// <inheritdoc />
    public Task<int> CountAsync(ProjectFilter filter, CancellationToken cancellationToken) => Filtered(_context.Set<Project>(), filter).CountAsync(cancellationToken);

    /// <inheritdoc />
    public async Task<IReadOnlyList<Guid>> ListFollowedIdsAsync(Guid sourceId, CancellationToken cancellationToken)
        => await _context.Set<Project>().AsNoTracking().Where(e => e.SourceId == sourceId && e.IsFollowed && e.Status == ProjectStatus.Active).OrderBy(e => e.LastPolledAt == null ? 0 : 1).ThenBy(e => e.LastPolledAt).ThenBy(e => e.Id).Select(e => e.Id).ToListAsync(cancellationToken).ConfigureAwait(false);

    /// <inheritdoc />
    public void Add(Project project)
    {
        ArgumentNullException.ThrowIfNull(project);
        _context.Set<Project>().Add(project);
    }

    private static IQueryable<Project> Filtered(IQueryable<Project> items, ProjectFilter filter)
    {
        ArgumentNullException.ThrowIfNull(filter);
        if (filter.SourceId is { } sourceId)
        {
            items = items.Where(e => e.SourceId == sourceId);
        }

        if (filter.IsFollowed is { } followed)
        {
            items = items.Where(e => e.IsFollowed == followed);
        }

        return items;
    }
}

/// <summary>Pull requests through the application's context.</summary>
public sealed class EfPullRequestStore : IPullRequestStore
{
    private readonly EolentDbContext _context;

    /// <summary>Creates the store.</summary>
    public EfPullRequestStore(EolentDbContext context)
    {
        ArgumentNullException.ThrowIfNull(context);
        _context = context;
    }

    /// <inheritdoc />
    public Task<PullRequest?> GetAsync(Guid id, CancellationToken cancellationToken) => _context.Set<PullRequest>().SingleOrDefaultAsync(e => e.Id == id, cancellationToken);

    /// <inheritdoc />
    public async Task<IReadOnlyList<PullRequest>> GetManyAsync(IReadOnlyCollection<Guid> ids, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(ids);
        var wanted = ids.ToList();
        return await _context.Set<PullRequest>().AsNoTracking().Where(e => wanted.Contains(e.Id)).ToListAsync(cancellationToken).ConfigureAwait(false);
    }

    /// <inheritdoc />
    public async Task<Page<PullRequest>> ListAsync(int limit, ListPosition? after, PullRequestFilter filter, CancellationToken cancellationToken)
    {
        // Newest host update first (PRD R6); a pull request the host gave no update time for sorts by when it was first seen. Keyset paging on that value and the id.
        var items = Filtered(_context.Set<PullRequest>().AsNoTracking(), filter);
        if (after is not null)
        {
            var (at, id) = (after.SortKey, after.Id);
            items = items.Where(e => (e.UpdatedAtHost ?? e.FirstSeenAt) < at || ((e.UpdatedAtHost ?? e.FirstSeenAt) == at && e.Id.CompareTo(id) < 0));
        }

        var rows = await items.OrderByDescending(static e => e.UpdatedAtHost ?? e.FirstSeenAt).ThenByDescending(static e => e.Id).Take(limit + 1).ToListAsync(cancellationToken).ConfigureAwait(false);
        return new Page<PullRequest>(rows.Take(limit).ToList(), rows.Count > limit);
    }

    /// <inheritdoc />
    public Task<int> CountAsync(PullRequestFilter filter, CancellationToken cancellationToken) => Filtered(_context.Set<PullRequest>(), filter).CountAsync(cancellationToken);

    // The text is compared row by row after the state and project indexes narrow the rows (ERD section 5): ToLower() on both sides.
#pragma warning disable CA1304, CA1311, CA1862
    private static IQueryable<PullRequest> Filtered(IQueryable<PullRequest> items, PullRequestFilter filter)
    {
        ArgumentNullException.ThrowIfNull(filter);
        if (filter.ProjectId is { } projectId)
        {
            items = items.Where(e => e.ProjectId == projectId);
        }

        if (filter.States is { Count: > 0 } states)
        {
            var wanted = states.ToList();
            items = items.Where(e => wanted.Contains(e.State));
        }

        if (!string.IsNullOrWhiteSpace(filter.Text))
        {
            var needle = filter.Text.Trim().ToLowerInvariant();
            items = items.Where(e => e.Title.ToLower().Contains(needle) || e.SourceBranch.ToLower().Contains(needle) || e.TargetBranch.ToLower().Contains(needle)
                || (e.AuthorName != null && e.AuthorName.ToLower().Contains(needle)));
        }

        return items;
    }
#pragma warning restore CA1304, CA1311, CA1862

    /// <inheritdoc />
    public async Task<IReadOnlyList<PullRequest>> ListOpenTrackedAsync(Guid projectId, CancellationToken cancellationToken)
        => await _context.Set<PullRequest>().Where(e => e.ProjectId == projectId && e.State == PullRequestState.Open).ToListAsync(cancellationToken).ConfigureAwait(false);

    /// <inheritdoc />
    public async Task<IReadOnlyList<PullRequest>> FindTrackedByNumbersAsync(Guid projectId, IReadOnlyCollection<int> numbers, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(numbers);
        var wanted = numbers.ToList();
        return await _context.Set<PullRequest>().Where(e => e.ProjectId == projectId && wanted.Contains(e.Number)).ToListAsync(cancellationToken).ConfigureAwait(false);
    }

    /// <inheritdoc />
    public void Add(PullRequest pullRequest)
    {
        ArgumentNullException.ThrowIfNull(pullRequest);
        _context.Set<PullRequest>().Add(pullRequest);
    }
}
