using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Branchyard.Templates.Contracts;
using Branchyard.Templates.Domain;

namespace Branchyard.Templates.Application;

/// <summary>
/// The version lookup other modules use (PRD K2, K3; ERD section 5): a published or retired version with its normalised definition, assembled from the rows frozen at publish.
/// A draft is never offered. The data layer's tenant filter decides what exists, so another tenant's version is the same as an unknown one.
/// </summary>
public sealed class TemplateVersionLookup : ITemplateVersionLookup
{
    private readonly ITemplateVersionStore _versions;

    /// <summary>Creates the lookup.</summary>
    public TemplateVersionLookup(ITemplateVersionStore versions)
    {
        ArgumentNullException.ThrowIfNull(versions);
        _versions = versions;
    }

    /// <inheritdoc />
    public async Task<TemplateVersionInfo?> GetAsync(Guid versionId, CancellationToken cancellationToken)
    {
        var version = await _versions.FindFrozenAsync(versionId, cancellationToken).ConfigureAwait(false);
        return version is null ? null : Info(version);
    }

    /// <inheritdoc />
    public async Task<IReadOnlyList<TemplateVersionInfo>> ListPublishedAsync(Guid templateId, CancellationToken cancellationToken)
    {
        var versions = await _versions.ListPublishedAsync(templateId, VersionLimits.MaxList, cancellationToken).ConfigureAwait(false);
        return [.. versions.Select(Info)];
    }

    /// <summary>The contract's form of a frozen version: the components in start order, each setting in the order written, <c>after</c> as names in start order (the rows keep no written order of <c>after</c>; a name appears once).</summary>
    internal static TemplateVersionInfo Info(TemplateVersion version)
    {
        ArgumentNullException.ThrowIfNull(version);
        if (version.IsDraft)
        {
            throw new InvalidOperationException("A draft is never offered to another module.");
        }

        var targets = version.Components.ToDictionary(static c => c.Id);
        var components = version.Components
            .OrderBy(static c => c.Position)
            .Select(c => new VersionComponent(
                c.Name,
                c.Position,
                c.Kind,
                c.ProjectId,
                c.ProjectKey,
                c.Image,
                c.Dockerfile,
                c.BuildContext,
                c.Command,
                c.Port,
                c.IsExposed,
                c.IsOneTime,
                c.MemoryLimitMb,
                c.CpuLimit,
                [.. c.Settings.OrderBy(static s => s.Position).Select(static s => new VersionSetting(s.Name, s.ValueTemplate))],
                [.. c.Waits.Select(w => targets[w.WaitsForId]).OrderBy(static t => t.Position).Select(static t => t.Name)]))
            .ToList();
        var definition = new VersionDefinition(version.DatabaseEngine!, version.DatabaseNamePattern, components);
        var state = version.State == VersionState.Retired ? TemplateVersionStates.Retired : TemplateVersionStates.Published;
        return new TemplateVersionInfo(version.Id, version.TemplateId, version.Number!.Value, state, version.DefinitionDigest!, definition);
    }
}
