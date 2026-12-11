using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;

namespace Branchyard.Sources.Contracts;

/// <summary>
/// What another module learns about a project (PRD K1): the facts it may keep a copy of (ADR 0009). It never carries a credential or anything of the source's connection (PRD K4).
/// </summary>
/// <param name="Id">The project's identifier.</param>
/// <param name="SourceId">The source it lives on.</param>
/// <param name="SourceKind">The kind of the source, for example <c>bitbucketServer</c>.</param>
/// <param name="HostKey">The host's grouping key, lower case.</param>
/// <param name="RepoKey">The host's repository key, lower case.</param>
/// <param name="Name">The display name.</param>
/// <param name="CloneUrl">The address the container engine clones from.</param>
/// <param name="DefaultBranch">The default branch, when known.</param>
/// <param name="State"><c>active</c> or <c>deactivated</c>. A deactivated project is kept, never deleted.</param>
public sealed record ProjectInfo(Guid Id, Guid SourceId, string SourceKind, string HostKey, string RepoKey, string Name, string CloneUrl, string? DefaultBranch, string State);

/// <summary>How a lookup by key ended (PRD K5).</summary>
public enum ProjectResolutionOutcome
{
    /// <summary>Exactly one project matches.</summary>
    Found,

    /// <summary>No project matches.</summary>
    NotFound,

    /// <summary>More than one project matches and no source name was given: never an arbitrary one of them.</summary>
    Ambiguous,
}

/// <summary>The answer of <see cref="IProjectLookup.ResolveByKeyAsync"/>.</summary>
/// <param name="Outcome">How it ended.</param>
/// <param name="Project">The project, only for <see cref="ProjectResolutionOutcome.Found"/>.</param>
public sealed record ProjectResolution(ProjectResolutionOutcome Outcome, ProjectInfo? Project);

/// <summary>The lookups of projects that other modules use instead of reading this module's tables (ADR 0009).</summary>
public interface IProjectLookup
{
    /// <summary>The most ids <see cref="GetManyAsync"/> accepts and the most items a search returns.</summary>
    public const int MaxItems = 200;

    /// <summary>One project by id, or null (an id this installation does not have).</summary>
    Task<ProjectInfo?> GetAsync(Guid id, CancellationToken cancellationToken);

    /// <summary>The projects with these ids (at most <see cref="MaxItems"/>); an unknown id is left out.</summary>
    Task<IReadOnlyList<ProjectInfo>> GetManyAsync(IReadOnlyCollection<Guid> ids, CancellationToken cancellationToken);

    /// <summary>The projects whose display name or keys contain the text (the case does not matter), at most <paramref name="limit"/> (1 to <see cref="MaxItems"/>).</summary>
    Task<IReadOnlyList<ProjectInfo>> SearchAsync(string text, int limit, CancellationToken cancellationToken);

    /// <summary>
    /// A project from its host key and repository key, and optionally the source's display name (PRD K5). Without a source name, more than one match is <see cref="ProjectResolutionOutcome.Ambiguous"/>;
    /// with one, the answer is exactly one project or none. Keys and the name are compared without regard to case.
    /// </summary>
    Task<ProjectResolution> ResolveByKeyAsync(string hostKey, string repoKey, string? sourceName, CancellationToken cancellationToken);
}
