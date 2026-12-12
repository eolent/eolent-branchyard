using System;
using System.Threading;
using System.Threading.Tasks;

namespace Branchyard.Sources.Contracts;

/// <summary>How a branch lookup ended (PRD K3).</summary>
public enum BranchLookupOutcome
{
    /// <summary>The branch exists; <see cref="BranchHeadResult.Commit"/> is its head.</summary>
    Found,

    /// <summary>This installation has no such project, or its source cannot be asked (deactivated, no credential).</summary>
    ProjectNotFound,

    /// <summary>The host answered and has no such branch.</summary>
    BranchNotFound,

    /// <summary>The host could not be asked or its answer could not be used; <see cref="BranchHeadResult.FailureCode"/> says why.</summary>
    HostFailed,
}

/// <summary>The answer of <see cref="IBranchLookup.GetHeadAsync"/>.</summary>
/// <param name="Outcome">How it ended.</param>
/// <param name="Commit">The head commit, for <see cref="BranchLookupOutcome.Found"/> only.</param>
/// <param name="FailureCode">For <see cref="BranchLookupOutcome.HostFailed"/> one of <c>unreachable</c>, <c>refused</c>, <c>unauthorised</c>, <c>rateLimited</c>, <c>unsupportedAnswer</c> or <c>failed</c>.</param>
public sealed record BranchHeadResult(BranchLookupOutcome Outcome, string? Commit = null, string? FailureCode = null);

/// <summary>
/// The branch lookup (PRD K3): it asks the code host at that moment, not the stored copy, so a consumer that needs the latest commit of a branch (a template that deploys a branch) gets it. Never a credential.
/// </summary>
public interface IBranchLookup
{
    /// <summary>The head commit of <paramref name="branch"/> in the project, asked of the host now.</summary>
    Task<BranchHeadResult> GetHeadAsync(Guid projectId, string branch, CancellationToken cancellationToken);
}
