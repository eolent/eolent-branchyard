using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using Branchyard.Templates.Contracts;

namespace Branchyard.Environments.Application;

/// <summary>
/// The stand-in for the templates module's <see cref="ITemplateVersionLookup"/> while that module does not offer one: no version is published, so nothing can be deployed. The module registers it with
/// <c>TryAdd</c>; the templates module registers the real lookup with <c>Add</c>, which wins whatever the order of the modules.
/// </summary>
public sealed class NoTemplateVersions : ITemplateVersionLookup
{
    /// <inheritdoc />
    public Task<TemplateVersionInfo?> GetAsync(Guid versionId, CancellationToken cancellationToken) => Task.FromResult<TemplateVersionInfo?>(null);

    /// <inheritdoc />
    public Task<IReadOnlyList<TemplateVersionInfo>> ListPublishedAsync(Guid templateId, CancellationToken cancellationToken) => Task.FromResult<IReadOnlyList<TemplateVersionInfo>>([]);
}
