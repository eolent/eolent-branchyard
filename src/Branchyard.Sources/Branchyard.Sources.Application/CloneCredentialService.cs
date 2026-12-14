using System;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Branchyard.Sources.Contracts;
using Branchyard.Sources.Domain;
using Eolent.Kernel.Audit;
using Eolent.Kernel.Persistence;
using Eolent.Kernel.Settings;
using Microsoft.Extensions.Logging;

namespace Branchyard.Sources.Application;

/// <summary>
/// The clone credential lookup (PRD K6), the one exception to PRD K4. It answers only for an active project of an active source with a credential, and only when the clone address names the source's own host,
/// so the credential is never handed out for another host than the one it was entered for (PRD S6). Every answer is audited with the project and the purpose, never the value; nothing is cached.
/// </summary>
public sealed partial class CloneCredentialService : ICloneCredentialLookup
{
    private readonly ISourceStore _sources;
    private readonly IProjectStore _projects;
    private readonly RecordSecret _secrets;
    private readonly IAuditTrail _audit;
    private readonly IUnitOfWork _unit;
    private readonly ILogger<CloneCredentialService> _logger;

    /// <summary>Creates the service.</summary>
    public CloneCredentialService(ISourceStore sources, IProjectStore projects, RecordSecret secrets, IAuditTrail audit, IUnitOfWork unit, ILogger<CloneCredentialService> logger)
    {
        ArgumentNullException.ThrowIfNull(sources);
        ArgumentNullException.ThrowIfNull(projects);
        ArgumentNullException.ThrowIfNull(secrets);
        ArgumentNullException.ThrowIfNull(audit);
        ArgumentNullException.ThrowIfNull(unit);
        ArgumentNullException.ThrowIfNull(logger);
        (_sources, _projects, _secrets, _audit, _unit, _logger) = (sources, projects, secrets, audit, unit, logger);
    }

    /// <inheritdoc />
    public async Task<CloneCredentialResult> GetAsync(Guid projectId, string purpose, CancellationToken cancellationToken)
    {
        if (string.IsNullOrEmpty(purpose) || purpose.Length > ICloneCredentialLookup.MaxPurposeLength || !purpose.All(static c => char.IsAsciiLetterOrDigit(c) || c == '-'))
        {
            throw new ArgumentException("The purpose is letters, digits and hyphens, at most " + ICloneCredentialLookup.MaxPurposeLength + " characters.", nameof(purpose));
        }

        if (await _projects.GetAsync(projectId, cancellationToken).ConfigureAwait(false) is not { } project
            || await _sources.GetAsync(project.SourceId, cancellationToken).ConfigureAwait(false) is not { } source)
        {
            return new CloneCredentialResult(CloneCredentialOutcome.NotFound);
        }

        if (!project.IsActive || source.Status == SourceStatus.Deactivated)
        {
            return new CloneCredentialResult(CloneCredentialOutcome.Inactive);
        }

        if (!source.IsPollable || source.AuthScheme != AuthSchemes.Basic || string.IsNullOrEmpty(source.Username))
        {
            return new CloneCredentialResult(CloneCredentialOutcome.NeedsCredential);
        }

        if (!IsOnSourceHost(source.BaseUrl, project.CloneUrl))
        {
            // A wrong clone address, not a normal answer: the id only, never an address with a credential in it.
            LogHostMismatch(_logger, project.Id);
            return new CloneCredentialResult(CloneCredentialOutcome.HostMismatch);
        }

        var password = _secrets.Reveal(SourceSecrets.Password, source.Id, source.Password!);
        if (string.IsNullOrEmpty(password))
        {
            return new CloneCredentialResult(CloneCredentialOutcome.NeedsCredential);
        }

        // The entry names the project and the purpose only; it is committed before the credential is handed out, so no credential leaves without its entry.
        _audit.RecordAction("sources", "Project", project.Id.ToString(), "clone-for-" + purpose.ToLowerInvariant());
        await _unit.CommitAsync(cancellationToken).ConfigureAwait(false);
        return new CloneCredentialResult(CloneCredentialOutcome.Found, new CloneCredential(project.CloneUrl, source.Username, password));
    }

    /// <summary>
    /// Whether <paramref name="cloneUrl"/> may receive the credential of the source at <paramref name="baseUrl"/> (PRD K6): both absolute, the same host and port, and the clone address uses <c>https</c>,
    /// or <c>http</c> only when the source's own address does (which S1 allowed). User information in the clone address is refused (PRD P2).
    /// </summary>
    public static bool IsOnSourceHost(string baseUrl, string cloneUrl)
    {
        if (!Uri.TryCreate(baseUrl, UriKind.Absolute, out var source) || !Uri.TryCreate(cloneUrl, UriKind.Absolute, out var clone))
        {
            return false;
        }

        var schemeAllowed = clone.Scheme == Uri.UriSchemeHttps || (clone.Scheme == Uri.UriSchemeHttp && source.Scheme == Uri.UriSchemeHttp);
        return schemeAllowed
            && string.IsNullOrEmpty(clone.UserInfo)
            && string.Equals(source.IdnHost, clone.IdnHost, StringComparison.OrdinalIgnoreCase)
            && source.Port == clone.Port;
    }

    [LoggerMessage(Level = LogLevel.Warning, Message = "The clone address of project {ProjectId} is not on its source's host; no clone credential was handed out.")]
    private static partial void LogHostMismatch(ILogger logger, Guid projectId);
}
