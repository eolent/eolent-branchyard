using System;
using Eolent.Kernel.Audit;
using Eolent.Kernel.Domain;
using Eolent.Kernel.Tenants;

namespace Branchyard.Sources.Domain;

/// <summary>
/// One account on a code host (PRD section 3, ERD "Source"). The state changes of the PRD (S4, S6, section 5) are methods here, so they are decided in one place and tested without a database.
/// </summary>
public sealed class Source : ITenantScoped, IVersioned
{
    /// <summary>The identifier, a UUIDv7 from <c>IIdGenerator</c>.</summary>
    public Guid Id { get; set; }

    /// <summary>The tenant the row belongs to; the data layer stamps it.</summary>
    public Guid TenantId { get; set; }

    /// <summary>The kind of host, see <see cref="SourceKinds"/>.</summary>
    public string Kind { get; set; } = SourceKinds.BitbucketServer;

    /// <summary>The display name.</summary>
    public string Name { get; set; } = string.Empty;

    /// <summary>The comparison key of <see cref="Name"/> (PRD S2).</summary>
    public string NameKey { get; set; } = string.Empty;

    /// <summary>The absolute address of the host, without a trailing slash.</summary>
    public string BaseUrl { get; set; } = string.Empty;

    /// <summary>The comparison key of <see cref="BaseUrl"/> (PRD S2).</summary>
    public string BaseUrlKey { get; set; } = string.Empty;

    /// <summary>The authentication scheme, see <see cref="AuthSchemes"/>.</summary>
    public string AuthScheme { get; set; } = AuthSchemes.Basic;

    /// <summary>The user name of <c>basic</c>; an identifier, not a secret.</summary>
    public string? Username { get; set; }

    /// <summary>The host's version as the last connection test reported it (PRD H6).</summary>
    public string? ServerVersion { get; set; }

    /// <summary>
    /// The protected text of the password (ADR 0026): written by <c>RecordSecret</c>, read only by the code host client at the moment of a call, never returned, logged, audited or sent in an event (PRD S1).
    /// This is the ERD's <c>credentialEncrypted</c> column.
    /// </summary>
    public string? Password { get; set; }

    /// <summary>When the credential was last set (shown to an administrator; the value never is).</summary>
    public DateTimeOffset? CredentialSetAt { get; set; }

    /// <summary>The state, see <see cref="SourceStatus"/>.</summary>
    public string Status { get; set; } = SourceStatus.NeedsCredential;

    /// <summary>Start of the last poll of this source, by the schedule or by a refresh (PRD R7).</summary>
    public DateTimeOffset? LastPolledAt { get; set; }

    /// <summary>The result of the last poll, see <see cref="PollStatus"/>.</summary>
    public string LastPollStatus { get; set; } = PollStatus.Never;

    /// <summary>One of the stable failure names (PRD H5) with a short text built from it; never the host's own text and never the credential (PRD S5).</summary>
    public string? LastPollError { get; set; }

    /// <summary>Polls failed in a row; 0 after a success.</summary>
    public int ConsecutiveFailures { get; set; }

    /// <summary>When the row was created.</summary>
    public DateTimeOffset CreatedAt { get; set; }

    /// <summary>The concurrency token; the data layer sets it.</summary>
    [AuditIgnore]
    public string Version { get; set; } = string.Empty;

    /// <summary>Bookkeeping that changes with every change.</summary>
    [AuditIgnore]
    public DateTimeOffset UpdatedAt { get; set; }

    /// <summary>Marks the start of a poll of this source, by the schedule or by a refresh (PRD R7): the ten second limit counts from here.</summary>
    public void StartPoll(DateTimeOffset now) => LastPolledAt = now;

    /// <summary>The last poll succeeded (PRD S5).</summary>
    public void RecordPollSuccess()
    {
        LastPollStatus = PollStatus.Ok;
        LastPollError = null;
        ConsecutiveFailures = 0;
    }

    /// <summary>The last poll failed with <paramref name="error"/>, a stable name with a short text built from it, never the host's text and never the credential (PRD S5).</summary>
    public void RecordPollFailure(string error)
    {
        ArgumentException.ThrowIfNullOrEmpty(error);
        LastPollStatus = PollStatus.Failed;
        LastPollError = error;
        ConsecutiveFailures++;
    }

    /// <summary>Whether a credential is stored.</summary>
    public bool HasCredential => !string.IsNullOrEmpty(Password);

    /// <summary>Whether the poll job may call this source: active, which the ERD allows only with a credential.</summary>
    public bool IsPollable => Status == SourceStatus.Active && HasCredential;

    /// <summary>Stores a new credential. A source that was waiting for one becomes active (PRD section 5); a deactivated one stays deactivated.</summary>
    public void SetCredential(string protectedPassword, DateTimeOffset now)
    {
        ArgumentException.ThrowIfNullOrEmpty(protectedPassword);
        Password = protectedPassword;
        CredentialSetAt = now;
        if (Status == SourceStatus.NeedsCredential)
        {
            Status = SourceStatus.Active;
        }
    }

    /// <summary>
    /// The credential is sent to the address of the source, so a change of the address or of the user name clears it (PRD S6). An active source becomes <c>needsCredential</c>; a deactivated one stays so
    /// and has no credential either, which is what the ERD allows.
    /// </summary>
    public void ClearCredential()
    {
        Password = null;
        CredentialSetAt = null;
        if (Status == SourceStatus.Active)
        {
            Status = SourceStatus.NeedsCredential;
        }
    }

    /// <summary>Switches polling off (PRD S4). The projects and pull requests stay readable.</summary>
    public void Deactivate() => Status = SourceStatus.Deactivated;

    /// <summary>
    /// Reactivates a deactivated source (PRD S4 and section 5): it becomes active only when it has a credential, otherwise <c>needsCredential</c>, and never active without one.
    /// </summary>
    public void Reactivate()
    {
        if (Status == SourceStatus.Deactivated)
        {
            Status = HasCredential ? SourceStatus.Active : SourceStatus.NeedsCredential;
        }
    }
}
