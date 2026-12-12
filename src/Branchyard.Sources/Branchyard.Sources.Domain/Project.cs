using System;
using Eolent.Kernel.Audit;
using Eolent.Kernel.Domain;
using Eolent.Kernel.Tenants;

namespace Branchyard.Sources.Domain;

/// <summary>One repository on a source (PRD section 3, ERD "Project").</summary>
public sealed class Project : ITenantScoped, IVersioned
{
    /// <summary>The identifier, a UUIDv7.</summary>
    public Guid Id { get; set; }

    /// <summary>The tenant the row belongs to; the data layer stamps it.</summary>
    public Guid TenantId { get; set; }

    /// <summary>The source it lives on (same module, a real foreign key including the tenant).</summary>
    public Guid SourceId { get; set; }

    /// <summary>The host's grouping key (the project key of Bitbucket Server), lower case.</summary>
    public string HostKey { get; set; } = string.Empty;

    /// <summary>The host's repository name or slug, lower case.</summary>
    public string RepoKey { get; set; } = string.Empty;

    /// <summary>The display name.</summary>
    public string Name { get; set; } = string.Empty;

    /// <summary>The default branch, refreshed by the poll (PRD P2).</summary>
    public string? DefaultBranch { get; set; }

    /// <summary>The address the container engine clones from.</summary>
    public string CloneUrl { get; set; } = string.Empty;

    /// <summary>The address a person opens.</summary>
    public string? WebUrl { get; set; }

    /// <summary>Whether the poll reads it (PRD P3); never true while deactivated (PRD P4).</summary>
    public bool IsFollowed { get; set; }

    /// <summary>The state, see <see cref="ProjectStatus"/>.</summary>
    public string Status { get; set; } = ProjectStatus.Active;

    /// <summary>Start of the last poll of this project.</summary>
    public DateTimeOffset? LastPolledAt { get; set; }

    /// <summary>The result of the last poll.</summary>
    public string LastPollStatus { get; set; } = PollStatus.Never;

    /// <summary>As on <see cref="Source.LastPollError"/>.</summary>
    public string? LastPollError { get; set; }

    /// <summary>When the row was created.</summary>
    public DateTimeOffset CreatedAt { get; set; }

    /// <summary>The concurrency token.</summary>
    [AuditIgnore]
    public string Version { get; set; } = string.Empty;

    /// <summary>Bookkeeping that changes with every change.</summary>
    [AuditIgnore]
    public DateTimeOffset UpdatedAt { get; set; }

    /// <summary>Whether the project is active.</summary>
    public bool IsActive => Status == ProjectStatus.Active;

    /// <summary>The key of the repository as a pull request names it: <c>hostKey/repoKey</c> (ERD, PullRequest.fromRepoKey).</summary>
    public string FullKey => HostKey + "/" + RepoKey;

    /// <summary>The poll of this project succeeded.</summary>
    public void RecordPollSuccess(DateTimeOffset now)
    {
        LastPolledAt = now;
        LastPollStatus = PollStatus.Ok;
        LastPollError = null;
    }

    /// <summary>The poll of this project failed with <paramref name="error"/> (PRD R4).</summary>
    public void RecordPollFailure(DateTimeOffset now, string error)
    {
        ArgumentException.ThrowIfNullOrEmpty(error);
        LastPolledAt = now;
        LastPollStatus = PollStatus.Failed;
        LastPollError = error;
    }

    /// <summary>The poll refreshes the display name and the default branch (PRD P2). A value the host did not give leaves the stored one. Answers whether something changed.</summary>
    public bool Refresh(string? name, string? defaultBranch)
    {
        var changed = false;
        if (!string.IsNullOrWhiteSpace(name) && name != Name)
        {
            Name = name;
            changed = true;
        }

        if (!string.IsNullOrWhiteSpace(defaultBranch) && defaultBranch != DefaultBranch)
        {
            DefaultBranch = defaultBranch;
            changed = true;
        }

        return changed;
    }

    /// <summary>Starts or stops following (PRD P3). Following a deactivated project is refused (PRD P4): the caller checks <see cref="IsActive"/> and answers with a message.</summary>
    public void SetFollowed(bool followed)
    {
        if (followed && !IsActive)
        {
            throw new InvalidOperationException("A deactivated project cannot be followed.");
        }

        IsFollowed = followed;
    }

    /// <summary>Deactivates the project and stops following it (PRD P4).</summary>
    public void Deactivate()
    {
        Status = ProjectStatus.Deactivated;
        IsFollowed = false;
    }

    /// <summary>Reactivates the project; it is not followed again until someone asks (PRD P4).</summary>
    public void Reactivate() => Status = ProjectStatus.Active;
}
