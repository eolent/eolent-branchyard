using System;
using Branchyard.Sources.Application;
using Branchyard.Sources.Contracts;
using Branchyard.Sources.Infrastructure;
using Eolent.Kernel.Data;
using Eolent.Kernel.Http;
using Eolent.Kernel.Jobs;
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
        services.TryAddScoped<CloneCredentialService>();
        services.TryAddScoped<PollSteps>();
        services.TryAddScoped<PollService>();

        // The code host client (PRD H2 to H5): time limits, repeats of reads only, a circuit and no redirects come from the platform. It checks addresses (PRD H8): a private host is reachable only when the operator lists its network under
        // Eolent:OutgoingAddresses:Clients:Sources.CodeHost:AllowedNetworks (Eolent ADR 0025). Each request names its own host; the address rules of a source (PRD S6) decide which names are possible.
        services.AddEolentHttpClient<ICodeHostClient, BitbucketServerClient>("Sources.CodeHost", options => options.CheckAddresses = true);

        // Other modules use this one only through its Contracts project (ADR 0009).
        services.TryAddScoped<IProjectLookup>(static provider => provider.GetRequiredService<ProjectService>());
        services.TryAddScoped<IBranchLookup>(static provider => provider.GetRequiredService<CodeHostService>());
        services.TryAddScoped<IPullRequestLookup>(static provider => provider.GetRequiredService<PullRequestService>());
        services.TryAddScoped<ICloneCredentialLookup>(static provider => provider.GetRequiredService<CloneCredentialService>());

        // Secrets of records: the re-encryption jobs walk these columns, and the host keeps its key ring (ADR 0026).
        services.AddEolentSecretColumn(SourceSecrets.Password);
        services.AddEolentJob<PollJob>(PollJob.Name);
    }
}
