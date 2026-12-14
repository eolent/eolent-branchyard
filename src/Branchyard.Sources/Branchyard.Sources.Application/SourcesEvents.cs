using System;

namespace Branchyard.Sources.Application;

/// <summary>The events of the module (PRD section 7). They carry ids, the number and, for a head commit change, the new commit, and never a title or an author's name (PRD R8).</summary>
public static class SourcesEvents
{
    /// <summary>A source was created.</summary>
    public const string SourceCreated = "sources.source.created";

    /// <summary>A source was changed.</summary>
    public const string SourceUpdated = "sources.source.updated";

    /// <summary>A source was deactivated.</summary>
    public const string SourceDeactivated = "sources.source.deactivated";

    /// <summary>A source was reactivated.</summary>
    public const string SourceReactivated = "sources.source.reactivated";

    /// <summary>A project was created.</summary>
    public const string ProjectCreated = "sources.project.created";

    /// <summary>A project was changed.</summary>
    public const string ProjectUpdated = "sources.project.updated";

    /// <summary>A project was deactivated.</summary>
    public const string ProjectDeactivated = "sources.project.deactivated";

    /// <summary>A project was reactivated.</summary>
    public const string ProjectReactivated = "sources.project.reactivated";

    /// <summary>A pull request was seen for the first time.</summary>
    public const string PullRequestCreated = "sources.pull-request.created";

    /// <summary>A pull request's head commit, branches, state or draft flag changed.</summary>
    public const string PullRequestUpdated = "sources.pull-request.updated";

    /// <summary>A pull request stopped being open.</summary>
    public const string PullRequestClosed = "sources.pull-request.closed";
}

/// <summary>The data of a source event: its id only.</summary>
/// <param name="SourceId">The source.</param>
public sealed record SourceEventData(Guid SourceId);

/// <summary>The data of a project event.</summary>
/// <param name="ProjectId">The project.</param>
/// <param name="SourceId">Its source.</param>
public sealed record ProjectEventData(Guid ProjectId, Guid SourceId);

/// <summary>The data of a pull request event. <paramref name="HeadCommit"/> is set for the event about a head commit change, so a consumer need not ask again.</summary>
/// <param name="PullRequestId">The pull request.</param>
/// <param name="ProjectId">Its project.</param>
/// <param name="Number">Its number at the host.</param>
/// <param name="HeadCommit">The new head commit, or null.</param>
/// <param name="IsDraft">The draft flag after the change, null when the host does not report drafts (PRD R9), so a consumer learns that a draft became ready.</param>
public sealed record PullRequestEventData(Guid PullRequestId, Guid ProjectId, int Number, string? HeadCommit, bool? IsDraft = null);
