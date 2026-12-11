using System;
using Branchyard.Sources.Application;
using Branchyard.Sources.Contracts;
using Branchyard.Sources.Infrastructure;
using Eolent.Kernel.Data;
using Eolent.Kernel.Http;
using Eolent.Kernel.Modules;
using Eolent.Kernel.Settings;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace Branchyard.Sources.Api;

/// <summary>
/// The Sources module. Add it with <c>builder.AddModule(new SourcesModule())</c>; the application's context must be given the module's model (<c>IModuleModel</c>), which this registers.
/// Map the operations with <c>endpoints.MapEolentSources()</c> and call <c>AddEolentListQueries()</c> for their cursors.
/// </summary>
public sealed class SourcesModule : EolentModule
{
    /// <inheritdoc />
    public override void ConfigureServices(IServiceCollection services)
    {
        ArgumentNullException.ThrowIfNull(services);
        services.TryAddEnumerable(ServiceDescriptor.Singleton<IModuleModel, SourcesModel>());
        services.TryAddScoped<ISourceStore, EfSourceStore>();
        services.TryAddScoped<IProjectStore, EfProjectStore>();
        services.TryAddScoped<IPullRequestStore, EfPullRequestStore>();
        services.TryAddScoped<ISourcesConfiguration, SettingsSourcesConfiguration>();
        services.TryAddScoped<SourceService>();
        services.TryAddScoped<ProjectService>();
        services.TryAddScoped<PullRequestService>();
        services.TryAddScoped<CodeHostService>();

        // The code host client (PRD H2 to H5): time limits, repeats of reads only, a circuit and no redirects come from the platform. It is registered without CheckAddresses, which is the exception of PRD H8:
        // the code hosts are on a private network, and the address of a source can be set only by an administrator and only to a host name of the required list (PRD S6). Each request names its own host.
        services.AddEolentHttpClient<ICodeHostClient, BitbucketServerClient>("Sources.CodeHost");

        // Other modules use this one only through its Contracts project (ADR 0009).
        services.TryAddScoped<IProjectLookup>(static provider => provider.GetRequiredService<ProjectService>());
        services.TryAddScoped<IPullRequestLookup>(static provider => provider.GetRequiredService<PullRequestService>());

        // Secrets of records: the re-encryption jobs walk these columns, and the host keeps its key ring (ADR 0026).
        services.AddEolentSecretColumn(SourceSecrets.Password);
    }
}
