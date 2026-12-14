using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;

namespace Branchyard.Sources.Contracts;

/// <summary>
/// What a consumer snapshots of a pull request (PRD K2); nothing else is promised. A pull request has no separate "active" flag: it is current exactly while <paramref name="State"/> is <c>open</c>.
/// </summary>
/// <param name="Id">The pull request's identifier.</param>
/// <param name="ProjectId">Its project.</param>
/// <param name="ProjectName">The project's display name.</param>
/// <param name="CloneUrl">The project's clone address.</param>
/// <param name="SourceKind">The kind of the source, for example <c>bitbucketServer</c>.</param>
/// <param name="Number">The number at the host.</param>
/// <param name="Title">The title.</param>
/// <param name="SourceBranch">The source branch.</param>
/// <param name="HeadCommit">The head commit of the source branch.</param>
/// <param name="State"><c>open</c>, <c>merged</c>, <c>declined</c> or <c>gone</c>.</param>
/// <param name="IsFromFork">True when the source branch lives in another repository, or the host did not say where: code of a repository that is not followed is not deployed.</param>
/// <param name="TargetBranch">The branch the pull request is to be merged into.</param>
/// <param name="IsDraft">Whether it is a draft; null when the host does not report drafts (PRD R9), never false for "unknown".</param>
public sealed record PullRequestInfo(Guid Id, Guid ProjectId, string ProjectName, string CloneUrl, string SourceKind, int Number, string Title, string SourceBranch, string HeadCommit, string State, bool IsFromFork, string TargetBranch, bool? IsDraft);

/// <summary>The lookups of pull requests that other modules use (PRD K1).</summary>
public interface IPullRequestLookup
{
    /// <summary>The most ids <see cref="GetManyAsync"/> accepts and the most items a search returns.</summary>
    public const int MaxItems = 200;

    /// <summary>One pull request by id, or null.</summary>
    Task<PullRequestInfo?> GetAsync(Guid id, CancellationToken cancellationToken);

    /// <summary>The pull requests with these ids (at most <see cref="MaxItems"/>); an unknown id is left out.</summary>
    Task<IReadOnlyList<PullRequestInfo>> GetManyAsync(IReadOnlyCollection<Guid> ids, CancellationToken cancellationToken);

    /// <summary>
    /// Pull requests of a project (all projects when <paramref name="projectId"/> is null) in the given state (<c>open</c> when null), whose title, branch names or author contain the text (blank: no text filter),
    /// newest update first, at most <paramref name="limit"/> (1 to <see cref="MaxItems"/>).
    /// </summary>
    Task<IReadOnlyList<PullRequestInfo>> SearchAsync(Guid? projectId, string? state, string? text, int limit, CancellationToken cancellationToken);
}
