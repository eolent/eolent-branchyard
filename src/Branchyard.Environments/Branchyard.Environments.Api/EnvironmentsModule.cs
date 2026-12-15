using System;
using Branchyard.Environments.Application;
using Branchyard.Environments.Application.Database;
using Branchyard.Environments.Application.Engine;
using Branchyard.Environments.Contracts;
using Branchyard.Environments.Infrastructure;
using Branchyard.Environments.Infrastructure.Database;
using Branchyard.Environments.Infrastructure.Komodo;
using Eolent.Kernel.Data;
using Eolent.Kernel.Http;
using Eolent.Kernel.Jobs;
using Eolent.Kernel.Modules;
using Eolent.Kernel.Settings;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace Branchyard.Environments.Api;

/// <summary>
/// The Environments module. Add it with <c>builder.AddModule(new EnvironmentsModule())</c> after the Sources and Templates modules (it uses their Contracts); the application's context must be given the module's
/// model (<c>IModuleModel</c>), which this registers. Map the operations with <c>endpoints.MapEolentEnvironments()</c>. The host needs the jobs module: the worker is the job <c>Environments.Work</c>.
/// </summary>
public sealed class EnvironmentsModule : EolentModule
{
    /// <inheritdoc />
    public override void ConfigureServices(IServiceCollection services)
    {
        ArgumentNullException.ThrowIfNull(services);
        services.TryAddEnumerable(ServiceDescriptor.Singleton<IModuleModel, EnvironmentModel>());
        services.TryAddScoped<IEnvironmentStore, EfEnvironmentStore>();
        services.TryAddScoped<IEnvironmentsConfiguration, SettingsEnvironmentsConfiguration>();
        services.TryAddScoped<IEnvironmentSecrets, RecordEnvironmentSecrets>();
        services.TryAddScoped<EnvironmentService>();
        services.TryAddScoped<EnvironmentWorker>();
        services.TryAddScoped<EnvironmentMaintenance>();

        // The engine (module map section 5): Komodo Core over HTTP. Its address is a setting, its key two secret settings. Komodo runs on the same machine or the private network, so the
        // address check of outside services is off: the address is set by an administrator, not by a user.
        services.TryAddScoped<IKomodoOptionsSource, SettingsKomodoOptionsSource>();
        services.AddEolentHttpClient<KomodoClient, KomodoClient>("Environments.Komodo", static options => options.CheckAddresses = false);
        services.TryAddScoped<IEnvironmentEngine, KomodoEngine>();

        // The shared database server (PRD D6): Branchyard creates and drops each environment's database and login with its administrator login, kept as settings.
        services.TryAddScoped<ISqlServerAdminSource, SettingsSqlServerAdminSource>();
        services.TryAddScoped<IEnvironmentDatabase, SqlServerEnvironmentDatabase>();

        // Other modules use this one only through its Contracts project (ADR 0009).
        services.TryAddScoped<IEnvironmentLookup>(static provider => provider.GetRequiredService<EnvironmentService>());

        // Secrets of records: the re-encryption jobs walk this column, and the host keeps its key ring (ADR 0026).
        services.AddEolentSecretColumn(EnvironmentSecretColumns.Generated);
        services.AddEolentJob<WorkJob>(WorkJob.Name);
        services.AddEolentJob<MaintenanceJob>(MaintenanceJob.Name);
    }
}
