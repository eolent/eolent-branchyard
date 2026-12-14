using System;
using Eolent.Kernel.Audit;
using Eolent.Kernel.Domain;
using Eolent.Kernel.Tenants;

namespace Branchyard.Sources.Domain;

/// <summary>What the host said about one open pull request. The code host client fills it; no product type crosses into the module (PRD H2).</summary>
/// <param name="Number">The host's number within the repository.</param>
/// <param name="Title">The title.</param>
/// <param name="AuthorName">The author's display name, when given.</param>
/// <param name="SourceBranch">The source branch.</param>
/// <param name="TargetBranch">The target branch.</param>
/// <param name="HeadCommit">The head commit of the source branch.</param>
/// <param name="FromRepoKey"><c>hostKey/repoKey</c> of the repository the source branch lives in, or null when the host does not say.</param>
/// <param name="WebUrl">The address a person opens.</param>
/// <param name="OpenedAt">When the host says it was opened.</param>
/// <param name="UpdatedAtHost">The host's last update.</param>
/// <param name="IsDraft">Whether it is a draft, or null when the host does not report drafts (PRD R9).</param>
public sealed record ObservedPullRequest(int Number, string Title, string? AuthorName, string SourceBranch, string TargetBranch, string HeadCommit, string? FromRepoKey, string? WebUrl, DateTimeOffset? OpenedAt, DateTimeOffset? UpdatedAtHost, bool? IsDraft = null);

/// <summary>What <see cref="PullRequest.Observe"/> or <see cref="PullRequest.Close"/> found, so the caller can publish the right event (PRD section 7).</summary>
public enum PullRequestChange
{
    /// <summary>Nothing changed.</summary>
    None,

    /// <summary>The title, branches, head commit, state or draft flag changed (event <c>updated</c>).</summary>
    Updated,

    /// <summary>It stopped being open (event <c>closed</c>).</summary>
    Closed,
}

/// <summary>A pull request of a project, refreshed by polling (PRD section 3, ERD "PullRequest"). Only metadata is stored (PRD R8).</summary>
public sealed class PullRequest : ITenantScoped, IVersioned
{
    /// <summary>The identifier, a UUIDv7.</summary>
    public Guid Id { get; set; }

    /// <summary>The tenant the row belongs to.</summary>
    public Guid TenantId { get; set; }

    /// <summary>The project it belongs to (same module).</summary>
    public Guid ProjectId { get; set; }

    /// <summary>The host's number within the repository; with the project it identifies the row (PRD R3).</summary>
    public int Number { get; set; }

    /// <summary>The title.</summary>
    public string Title { get; set; } = string.Empty;

    /// <summary>The author's display name: personal data, a sensitive property, in no event and masked in logs (PRD R8).</summary>
    public string? AuthorName { get; set; }

    /// <summary>The source branch.</summary>
    public string SourceBranch { get; set; } = string.Empty;

    /// <summary>The target branch.</summary>
    public string TargetBranch { get; set; } = string.Empty;

    /// <summary>The head commit of the source branch.</summary>
    public string HeadCommit { get; set; } = string.Empty;

    /// <summary><c>hostKey/repoKey</c> of the repository the source branch lives in, when the host says it.</summary>
    public string? FromRepoKey { get; set; }

    /// <summary>True when the source branch lives in another repository, and also when the host does not say (PRD R5).</summary>
    public bool IsFromFork { get; set; }

    /// <summary>Whether it is a draft; null when the host does not report drafts (PRD R9).</summary>
    public bool? IsDraft { get; set; }

    /// <summary>The state, see <see cref="PullRequestState"/>.</summary>
    public string State { get; set; } = PullRequestState.Open;

    /// <summary>The address a person opens.</summary>
    public string? WebUrl { get; set; }

    /// <summary>When the host says it was opened.</summary>
    public DateTimeOffset? OpenedAt { get; set; }

    /// <summary>The host's last update; the list is ordered by it (PRD R6).</summary>
    public DateTimeOffset? UpdatedAtHost { get; set; }

    /// <summary>Set when the state leaves <c>open</c>, null while open.</summary>
    public DateTimeOffset? ClosedAt { get; set; }

    /// <summary>When the poll first saw it.</summary>
    public DateTimeOffset FirstSeenAt { get; set; }

    /// <summary>The last poll that saw it open.</summary>
    public DateTimeOffset LastSeenAt { get; set; }

    /// <summary>When the row was created.</summary>
    public DateTimeOffset CreatedAt { get; set; }

    /// <summary>The concurrency token; a poll that read the row earlier skips it when this moved (ERD section 4).</summary>
    [AuditIgnore]
    public string Version { get; set; } = string.Empty;

    /// <summary>Bookkeeping that changes with every change.</summary>
    [AuditIgnore]
    public DateTimeOffset UpdatedAt { get; set; }

    /// <summary>
    /// Whether a pull request whose source branch lives in <paramref name="fromRepoKey"/> counts as from a fork of the project <paramref name="projectFullKey"/> (PRD R5): different repository, and also unknown,
    /// because code of an unknown repository is never deployed. Keys are compared without regard to case.
    /// </summary>
    public static bool IsFork(string projectFullKey, string? fromRepoKey)
    {
        ArgumentNullException.ThrowIfNull(projectFullKey);
        return string.IsNullOrWhiteSpace(fromRepoKey)
            || !string.Equals(projectFullKey, fromRepoKey.Trim(), StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>A new row for a pull request seen for the first time, open (PRD R2).</summary>
    public static PullRequest FirstSeen(Guid id, Guid projectId, string projectFullKey, ObservedPullRequest seen, DateTimeOffset now)
    {
        ArgumentNullException.ThrowIfNull(seen);
        var pullRequest = new PullRequest { Id = id, ProjectId = projectId, Number = seen.Number, FirstSeenAt = now, CreatedAt = now, UpdatedAt = now };
        pullRequest.ApplyObserved(projectFullKey, seen);
        pullRequest.LastSeenAt = now;
        return pullRequest;
    }

    /// <summary>
    /// The host lists this pull request as open (PRD R2 and section 5). It is updated when its title, branches, head commit, state or draft flag changed; one that was merged, declined or gone and is listed as open
    /// again (reopened, or only unreachable) returns to open and its closing time is cleared. Always refreshes <see cref="LastSeenAt"/> and answers <see cref="PullRequestChange.Updated"/> only when
    /// something an event would report changed, so a second identical poll changes nothing (PRD R3).
    /// </summary>
    public PullRequestChange Observe(string projectFullKey, ObservedPullRequest seen, DateTimeOffset now)
    {
        ArgumentNullException.ThrowIfNull(seen);
        var before = (Title, SourceBranch, TargetBranch, HeadCommit, State, IsDraft);
        var reopened = State != PullRequestState.Open;
        ApplyObserved(projectFullKey, seen);
        State = PullRequestState.Open;
        ClosedAt = null;
        LastSeenAt = now;
        var changed = reopened || before != (Title, SourceBranch, TargetBranch, HeadCommit, State, IsDraft);
        if (changed)
        {
            UpdatedAt = now;
        }

        return changed ? PullRequestChange.Updated : PullRequestChange.None;
    }

    /// <summary>
    /// A pull request that is no longer listed as open takes the state the host reports, <c>merged</c> or <c>declined</c>, or <c>gone</c> when the host cannot say (PRD R2). It is kept, never deleted.
    /// A pull request that is not open any more is left alone.
    /// </summary>
    public PullRequestChange Close(string reportedState, DateTimeOffset now)
    {
        if (State != PullRequestState.Open)
        {
            return PullRequestChange.None;
        }

        State = reportedState is PullRequestState.Merged or PullRequestState.Declined ? reportedState : PullRequestState.Gone;
        ClosedAt = now;
        UpdatedAt = now;
        return PullRequestChange.Closed;
    }

    private void ApplyObserved(string projectFullKey, ObservedPullRequest seen)
    {
        Title = seen.Title;
        AuthorName = seen.AuthorName;
        SourceBranch = seen.SourceBranch;
        TargetBranch = seen.TargetBranch;
        HeadCommit = seen.HeadCommit;
        IsDraft = seen.IsDraft;
        FromRepoKey = string.IsNullOrWhiteSpace(seen.FromRepoKey) ? null : seen.FromRepoKey.Trim().ToLowerInvariant();
        IsFromFork = IsFork(projectFullKey, FromRepoKey);
        WebUrl = seen.WebUrl;
        OpenedAt = seen.OpenedAt;
        UpdatedAtHost = seen.UpdatedAtHost;
    }
}
