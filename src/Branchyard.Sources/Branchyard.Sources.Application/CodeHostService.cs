using System;
using System.Threading;
using System.Threading.Tasks;
using Branchyard.Sources.Contracts;
using Branchyard.Sources.Domain;
using Eolent.Kernel.Errors;
using Eolent.Kernel.Persistence;
using Eolent.Kernel.Settings;

namespace Branchyard.Sources.Application;

/// <summary>What a connection test answered (PRD S3): success with the host's version, or the stable name of the failure. Never the credential.</summary>
/// <param name="Success">Whether the host accepted the connection.</param>
/// <param name="ServerVersion">The host's version, on success.</param>
/// <param name="ErrorCode">One of <see cref="CodeHostFailures"/>, on failure.</param>
public sealed record ConnectionTestResult(bool Success, string? ServerVersion, string? ErrorCode);

/// <summary>
/// Calls to a code host on behalf of a person: the connection test (PRD S3) and the discovery of repositories (PRD P1). The credential is decrypted for the call and not kept (PRD H3).
/// </summary>
public sealed class CodeHostService : IBranchLookup
{
    private readonly ISourceStore _sources;
    private readonly IProjectStore _projects;
    private readonly ICodeHostClient _client;
    private readonly RecordSecret _secrets;
    private readonly IUnitOfWork _unit;
    private readonly TimeProvider _time;

    /// <summary>Creates the service.</summary>
    public CodeHostService(ISourceStore sources, IProjectStore projects, ICodeHostClient client, RecordSecret secrets, IUnitOfWork unit, TimeProvider time)
    {
        ArgumentNullException.ThrowIfNull(sources);
        ArgumentNullException.ThrowIfNull(projects);
        ArgumentNullException.ThrowIfNull(client);
        ArgumentNullException.ThrowIfNull(secrets);
        ArgumentNullException.ThrowIfNull(unit);
        ArgumentNullException.ThrowIfNull(time);
        (_sources, _projects, _client, _secrets, _unit, _time) = (sources, projects, client, secrets, unit, time);
    }

    /// <summary>
    /// Tests the connection of a source (PRD S3). It changes nothing but the recorded host version (PRD H6). A source with no credential answers <c>unauthorised</c> without a call.
    /// </summary>
    public async Task<ConnectionTestResult> TestConnectionAsync(Guid sourceId, CancellationToken cancellationToken)
    {
        var source = await _sources.GetAsync(sourceId, cancellationToken).ConfigureAwait(false) ?? throw EolentException.NotFound();
        if (!source.HasCredential)
        {
            return new ConnectionTestResult(false, null, CodeHostFailures.Unauthorised);
        }

        try
        {
            var version = await _client.TestConnectionAsync(Connect(source), cancellationToken).ConfigureAwait(false);
            if (source.ServerVersion != version)
            {
                source.ServerVersion = version;
                source.UpdatedAt = _time.GetUtcNow();
                await _unit.CommitAsync(cancellationToken).ConfigureAwait(false);
            }

            return new ConnectionTestResult(true, version, null);
        }
        catch (CodeHostException failure)
        {
            // A host that answers but is older than the oldest supported version no longer counts as the version recorded before.
            if (failure.Code == CodeHostFailures.UnsupportedAnswer && source.ServerVersion is not null)
            {
                source.ServerVersion = null;
                source.UpdatedAt = _time.GetUtcNow();
                await _unit.CommitAsync(cancellationToken).ConfigureAwait(false);
            }

            return new ConnectionTestResult(false, null, failure.Code);
        }
    }

    /// <inheritdoc />
    public async Task<BranchHeadResult> GetHeadAsync(Guid projectId, string branch, CancellationToken cancellationToken)
    {
        if (string.IsNullOrWhiteSpace(branch) || await _projects.GetAsync(projectId, cancellationToken).ConfigureAwait(false) is not { } project
            || await _sources.GetAsync(project.SourceId, cancellationToken).ConfigureAwait(false) is not { IsPollable: true } source)
        {
            return new BranchHeadResult(BranchLookupOutcome.ProjectNotFound);
        }

        try
        {
            var head = await _client.GetBranchHeadAsync(Connect(source), project.HostKey, project.RepoKey, branch.Trim(), cancellationToken).ConfigureAwait(false);
            return new BranchHeadResult(BranchLookupOutcome.Found, head);
        }
        catch (CodeHostException failure) when (failure.Code == CodeHostFailures.NotFound)
        {
            return new BranchHeadResult(BranchLookupOutcome.BranchNotFound);
        }
        catch (CodeHostException failure)
        {
            return new BranchHeadResult(BranchLookupOutcome.HostFailed, null, failure.Code);
        }
    }

    /// <summary>The repositories a source offers, not stored (PRD P1). A failure of the host is an error with its stable name.</summary>
    public async Task<HostPage<HostRepository>> ListRepositoriesAsync(Guid sourceId, string? hostKey, int start, CancellationToken cancellationToken)
    {
        var source = await _sources.GetAsync(sourceId, cancellationToken).ConfigureAwait(false) ?? throw EolentException.NotFound();
        if (!source.HasCredential)
        {
            throw CodeHostErrors.Of(CodeHostFailures.Unauthorised);
        }

        try
        {
            return await _client.ListRepositoriesAsync(Connect(source), string.IsNullOrWhiteSpace(hostKey) ? null : hostKey.Trim(), Math.Max(0, start), cancellationToken).ConfigureAwait(false);
        }
        catch (CodeHostException failure)
        {
            throw CodeHostErrors.Of(failure.Code);
        }
    }

    private CodeHostConnection Connect(Source source)
    {
        var password = _secrets.Reveal(SourceSecrets.Password, source.Id, source.Password!) ?? throw new CodeHostException(CodeHostFailures.Unauthorised);
        return new CodeHostConnection(source.BaseUrl, source.AuthScheme, source.Username, password);
    }
}

/// <summary>The errors a person sees when a code host call fails: a module code per stable failure name, never the host's text.</summary>
public static class CodeHostErrors
{
    /// <summary>The error of a failure name. <c>notFound</c> is 404, the rest 502: the application is fine, the host it asked is not.</summary>
    public static EolentException Of(string failure) => EolentException.Of("Sources.CodeHost." + char.ToUpperInvariant(failure[0]) + failure[1..], failure == CodeHostFailures.NotFound ? 404 : 502);
}
