using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using Branchyard.Sources.Domain;

namespace Branchyard.Sources.Application;

/// <summary>The stable names of a code host failure (PRD H5). Only the name, never the host's own text, reaches a record, a log line or a client.</summary>
public static class CodeHostFailures
{
    /// <summary>Nothing answers: the network path, the VPN or the host is down.</summary>
    public const string Unreachable = "unreachable";

    /// <summary>The host answers and refuses the connection.</summary>
    public const string Refused = "refused";

    /// <summary>The credential is not accepted.</summary>
    public const string Unauthorised = "unauthorised";

    /// <summary>The repository, pull request or branch does not exist.</summary>
    public const string NotFound = "notFound";

    /// <summary>The host asks to slow down.</summary>
    public const string RateLimited = "rateLimited";

    /// <summary>The host answered something the client cannot read, or is older than the oldest supported version.</summary>
    public const string UnsupportedAnswer = "unsupportedAnswer";

    /// <summary>Anything else.</summary>
    public const string Failed = "failed";
}

/// <summary>A call to a code host failed. <see cref="Code"/> is one of <see cref="CodeHostFailures"/>; the message is built from it and never carries the host's text or the credential.</summary>
public sealed class CodeHostException : Exception
{
    /// <summary>Creates the exception.</summary>
    public CodeHostException(string code, Exception? innerException = null)
        : base("The code host call failed: " + code, innerException)
    {
        Code = code;
    }

    /// <summary>One of <see cref="CodeHostFailures"/>.</summary>
    public string Code { get; }
}

/// <summary>
/// What one call needs to reach a source, made for the call and never stored: the password is decrypted just before and dropped after (PRD H3). <see cref="ToString"/> hides it.
/// </summary>
/// <param name="BaseUrl">The address of the host, without a trailing slash.</param>
/// <param name="AuthScheme">One of <see cref="AuthSchemes"/>.</param>
/// <param name="Username">The user name of <c>basic</c>.</param>
/// <param name="Password">The decrypted password.</param>
public sealed record CodeHostConnection(string BaseUrl, string AuthScheme, string? Username, string Password)
{
    /// <inheritdoc />
    public override string ToString() => $"CodeHostConnection {{ BaseUrl = {BaseUrl}, AuthScheme = {AuthScheme} }}";
}

/// <summary>A repository a host offers (PRD P1).</summary>
/// <param name="HostKey">The host's grouping key (a Bitbucket project key).</param>
/// <param name="RepoKey">The host's repository name (a slug).</param>
/// <param name="Name">The display name.</param>
/// <param name="DefaultBranch">The default branch, when the listing says.</param>
/// <param name="CloneUrl">The <c>https</c> clone address, or null when the host offers none.</param>
/// <param name="WebUrl">The address a person opens.</param>
public sealed record HostRepository(string HostKey, string RepoKey, string Name, string? DefaultBranch, string? CloneUrl, string? WebUrl);

/// <summary>A pull request as a host reports it, in the module's own terms (PRD H2).</summary>
/// <param name="Observed">The fields the module stores.</param>
/// <param name="State">One of <see cref="PullRequestState"/>.</param>
public sealed record HostPullRequest(ObservedPullRequest Observed, string State);

/// <summary>One page of a host's answer.</summary>
/// <typeparam name="T">The kind of item.</typeparam>
/// <param name="Items">The items of the page.</param>
/// <param name="NextStart">Where the next page starts, or null when this was the last.</param>
public sealed record HostPage<T>(IReadOnlyList<T> Items, int? NextStart);

/// <summary>
/// The only code that knows a product's wire format (PRD H2, ERD section 7). One implementation per product; every failure is a <see cref="CodeHostException"/>. No product type crosses this interface.
/// </summary>
public interface ICodeHostClient
{
    /// <summary>Asks the host for its version (PRD S3, H6). A version older than the oldest supported one fails with <see cref="CodeHostFailures.UnsupportedAnswer"/>.</summary>
    Task<string> TestConnectionAsync(CodeHostConnection connection, CancellationToken cancellationToken);

    /// <summary>The repositories the host offers, of one host key when given (PRD P1), one page from <paramref name="start"/>.</summary>
    Task<HostPage<HostRepository>> ListRepositoriesAsync(CodeHostConnection connection, string? hostKey, int start, CancellationToken cancellationToken);

    /// <summary>One repository (PRD P2): the host's display name and addresses. One request. Its <see cref="HostRepository.DefaultBranch"/> is not read here; see <see cref="GetDefaultBranchAsync"/>.</summary>
    Task<HostRepository> GetRepositoryAsync(CodeHostConnection connection, string hostKey, string repoKey, CancellationToken cancellationToken);

    /// <summary>The default branch of a repository (PRD P2), one request of its own so that the poll can charge it to its budget. A repository with no default branch (no commits) answers null.</summary>
    Task<string?> GetDefaultBranchAsync(CodeHostConnection connection, string hostKey, string repoKey, CancellationToken cancellationToken);

    /// <summary>One page of the open pull requests of a repository, newest first (PRD R1, H7).</summary>
    Task<HostPage<HostPullRequest>> ListOpenPullRequestsAsync(CodeHostConnection connection, string hostKey, string repoKey, int start, CancellationToken cancellationToken);

    /// <summary>One pull request with its state (PRD R2).</summary>
    Task<HostPullRequest> GetPullRequestAsync(CodeHostConnection connection, string hostKey, string repoKey, int number, CancellationToken cancellationToken);

    /// <summary>The head commit of a branch (PRD K3), or <see cref="CodeHostFailures.NotFound"/>.</summary>
    Task<string> GetBranchHeadAsync(CodeHostConnection connection, string hostKey, string repoKey, string branch, CancellationToken cancellationToken);
}
