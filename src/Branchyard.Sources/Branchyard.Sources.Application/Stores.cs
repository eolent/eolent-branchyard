using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using Branchyard.Sources.Domain;

namespace Branchyard.Sources.Application;

/// <summary>The position after which the next page starts: the last item of the previous page, in the order of the list.</summary>
/// <param name="SortKey">The value the list is ordered by for the last item.</param>
/// <param name="Id">Its identifier, which breaks ties.</param>
public sealed record ListPosition(DateTimeOffset SortKey, Guid Id);

/// <summary>A page of a list.</summary>
/// <typeparam name="T">The kind of item.</typeparam>
/// <param name="Items">The items of the page, at most the limit.</param>
/// <param name="HasMore">Whether more items follow the last one.</param>
public sealed record Page<T>(IReadOnlyList<T> Items, bool HasMore);

/// <summary>The filter of the list of projects.</summary>
/// <param name="SourceId">Only the projects of this source, or null.</param>
/// <param name="IsFollowed">Only followed (or only not followed) projects, or null.</param>
public sealed record ProjectFilter(Guid? SourceId = null, bool? IsFollowed = null);

/// <summary>
/// The filter of the list of pull requests (PRD R6). A null or blank value filters nothing.
/// </summary>
/// <param name="ProjectId">Only this project, or null.</param>
/// <param name="States">Only these states; null means <c>open</c> (the default of the list), an empty list means every state.</param>
/// <param name="Text">Text in the title, the branch names or the author, compared without regard to case, or null.</param>
public sealed record PullRequestFilter(Guid? ProjectId = null, IReadOnlyList<string>? States = null, string? Text = null);

/// <summary>The persistence of sources. The Infrastructure layer implements it; the Application layer knows nothing of the database.</summary>
public interface ISourceStore
{
    /// <summary>One tracked source of the current tenant, or null.</summary>
    Task<Source?> GetAsync(Guid id, CancellationToken cancellationToken);

    /// <summary>The sources with these ids (not tracked).</summary>
    Task<IReadOnlyList<Source>> GetManyAsync(IReadOnlyCollection<Guid> ids, CancellationToken cancellationToken);

    /// <summary>The source with this display-name key other than <paramref name="exceptId"/>, or null (PRD S2).</summary>
    Task<Source?> FindByNameKeyAsync(string nameKey, Guid? exceptId, CancellationToken cancellationToken);

    /// <summary>The source of this kind and address key other than <paramref name="exceptId"/>, or null (PRD S2).</summary>
    Task<Source?> FindByAddressKeyAsync(string kind, string baseUrlKey, Guid? exceptId, CancellationToken cancellationToken);

    /// <summary>A page of the sources, newest first, after <paramref name="after"/> when given.</summary>
    Task<Page<Source>> ListAsync(int limit, ListPosition? after, CancellationToken cancellationToken);

    /// <summary>The ids of the sources the poll may call: active, with a credential (PRD S4, S6).</summary>
    Task<IReadOnlyList<Guid>> ListPollableIdsAsync(CancellationToken cancellationToken);

    /// <summary>How many sources there are.</summary>
    Task<int> CountAsync(CancellationToken cancellationToken);

    /// <summary>Starts tracking a new row; the unit of work saves it.</summary>
    void Add(Source source);
}

/// <summary>The persistence of projects.</summary>
public interface IProjectStore
{
    /// <summary>One tracked project, or null.</summary>
    Task<Project?> GetAsync(Guid id, CancellationToken cancellationToken);

    /// <summary>The projects with these ids (not tracked).</summary>
    Task<IReadOnlyList<Project>> GetManyAsync(IReadOnlyCollection<Guid> ids, CancellationToken cancellationToken);

    /// <summary>The project of this source with these (lower-case) keys, or null (PRD P1).</summary>
    Task<Project?> FindAsync(Guid sourceId, string hostKey, string repoKey, CancellationToken cancellationToken);

    /// <summary>At most <paramref name="limit"/> projects with these (lower-case) keys on any source, to tell none, one and several apart (PRD K5).</summary>
    Task<IReadOnlyList<Project>> FindByKeysAsync(string hostKey, string repoKey, int limit, CancellationToken cancellationToken);

    /// <summary>The projects whose display name or keys contain the text, at most <paramref name="limit"/>.</summary>
    Task<IReadOnlyList<Project>> SearchAsync(string text, int limit, CancellationToken cancellationToken);

    /// <summary>A page of the projects that pass the filter, newest first.</summary>
    Task<Page<Project>> ListAsync(int limit, ListPosition? after, ProjectFilter filter, CancellationToken cancellationToken);

    /// <summary>How many projects pass the filter.</summary>
    Task<int> CountAsync(ProjectFilter filter, CancellationToken cancellationToken);

    /// <summary>The ids of the followed, active projects of a source, the one polled least recently first, never polled before the rest (PRD H7).</summary>
    Task<IReadOnlyList<Guid>> ListFollowedIdsAsync(Guid sourceId, CancellationToken cancellationToken);

    /// <summary>Starts tracking a new row.</summary>
    void Add(Project project);
}

/// <summary>The persistence of pull requests.</summary>
public interface IPullRequestStore
{
    /// <summary>One pull request, or null.</summary>
    Task<PullRequest?> GetAsync(Guid id, CancellationToken cancellationToken);

    /// <summary>The pull requests with these ids (not tracked).</summary>
    Task<IReadOnlyList<PullRequest>> GetManyAsync(IReadOnlyCollection<Guid> ids, CancellationToken cancellationToken);

    /// <summary>The pull requests that pass the filter, ordered by the host's last update (the first seen time when the host gave none), newest first (PRD R6), at most <paramref name="limit"/> and after <paramref name="after"/>.</summary>
    Task<Page<PullRequest>> ListAsync(int limit, ListPosition? after, PullRequestFilter filter, CancellationToken cancellationToken);

    /// <summary>How many pull requests pass the filter.</summary>
    Task<int> CountAsync(PullRequestFilter filter, CancellationToken cancellationToken);

    /// <summary>The tracked pull requests of a project that are open.</summary>
    Task<IReadOnlyList<PullRequest>> ListOpenTrackedAsync(Guid projectId, CancellationToken cancellationToken);

    /// <summary>The tracked pull requests of a project with these numbers, in any state.</summary>
    Task<IReadOnlyList<PullRequest>> FindTrackedByNumbersAsync(Guid projectId, IReadOnlyCollection<int> numbers, CancellationToken cancellationToken);

    /// <summary>Starts tracking a new row; the unit of work saves it.</summary>
    void Add(PullRequest pullRequest);
}
