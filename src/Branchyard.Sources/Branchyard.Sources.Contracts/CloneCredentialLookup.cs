using System;
using System.Text;
using System.Threading;
using System.Threading.Tasks;

namespace Branchyard.Sources.Contracts;

/// <summary>What the clone credential lookup answered (PRD K6).</summary>
public enum CloneCredentialOutcome
{
    /// <summary>The credential is in the answer.</summary>
    Found,

    /// <summary>No such project.</summary>
    NotFound,

    /// <summary>The project or its source is deactivated.</summary>
    Inactive,

    /// <summary>The source has no credential (its address or user name changed, PRD S6).</summary>
    NeedsCredential,

    /// <summary>The clone address does not name the source's own host over an allowed scheme, so the credential is not handed out for it.</summary>
    HostMismatch,
}

/// <summary>
/// What is needed to clone one project at one moment (PRD K6): hold it for one use and drop it. It is never logged, stored, put in an event or returned by an operation;
/// <see cref="ToString"/> leaves the password out.
/// </summary>
/// <param name="CloneUrl">The project's clone address, on the source's own host.</param>
/// <param name="Username">The source's user name.</param>
/// <param name="Password">The source's password.</param>
public sealed record CloneCredential(string CloneUrl, string Username, string Password)
{
    private bool PrintMembers(StringBuilder builder)
    {
        ArgumentNullException.ThrowIfNull(builder);
        builder.Append("CloneUrl = ").Append(CloneUrl).Append(", Username = ").Append(Username).Append(", Password = ***");
        return true;
    }
}

/// <summary>The answer of <see cref="ICloneCredentialLookup.GetAsync"/>: an outcome, and the credential when it is <see cref="CloneCredentialOutcome.Found"/>.</summary>
/// <param name="Outcome">What was found.</param>
/// <param name="Credential">The credential, only when found.</param>
public sealed record CloneCredentialResult(CloneCredentialOutcome Outcome, CloneCredential? Credential = null);

/// <summary>
/// The only way a credential leaves the module (PRD K4, K6): what a consumer needs to clone one project now, for example to read its code for a review. Every answer is audited with the project and the purpose,
/// never the value. Nothing is cached. The account's rights at the host are the installation's choice; use an account that can only read.
/// </summary>
public interface ICloneCredentialLookup
{
    /// <summary>The longest purpose.</summary>
    public const int MaxPurposeLength = 40;

    /// <summary>
    /// The clone credential of an active project of an active source. <paramref name="purpose"/> names why, in letters, digits and hyphens (for example <c>review</c>); it goes into the audit entry.
    /// </summary>
    /// <remarks>It commits the unit of work of the <c>sources</c> module to save its audit entry before it answers, so call it from a scope with no unsaved change of that module.</remarks>
    /// <exception cref="ArgumentException">The purpose is empty, too long or not letters, digits and hyphens.</exception>
    Task<CloneCredentialResult> GetAsync(Guid projectId, string purpose, CancellationToken cancellationToken);
}
