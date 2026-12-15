using System;
using System.Threading;
using System.Threading.Tasks;
using Branchyard.Environments.Application.Rendering;
using Eolent.Kernel.Settings;

namespace Branchyard.Environments.Application;

/// <summary>The settings the module declares in its manifest (ERD section 3). All are tenant-scoped, read in the current tenant's context (a single deployment has one tenant, and its global values cannot be set): set them with <c>PUT /api/v1/settings/{name}</c> as an administrator.</summary>
public static class EnvironmentsSettings
{
    /// <summary>The most environments that may exist (not destroyed) at once, running or stopped. 10 by default.</summary>
    public const string MaxEnvironments = "Environments.MaxEnvironments";

    /// <summary>The workdays a new environment lives when the request names none (PRD E5). 3 by default.</summary>
    public const string DefaultExpiryWorkdays = "Environments.DefaultExpiryWorkdays";

    /// <summary>The most workdays from now an expiry may be, at creation and by extending (PRD E5). 10 by default.</summary>
    public const string MaxExpiryWorkdays = "Environments.MaxExpiryWorkdays";

    /// <summary>The workdays a stopped environment stays before it is destroyed, counted from its last stop (PRD E5). 3 by default.</summary>
    public const string DestroyGraceWorkdays = "Environments.DestroyGraceWorkdays";

    /// <summary>The mount point of the engine server's data disk, whose use the report shows and warns about (PRD M2). "/" by default.</summary>
    public const string DataMount = "Environments.Komodo.DataMount";

    /// <summary>The days a deployment keeps its log tail after it finished (PRD M3). 7 by default.</summary>
    public const string LogRetentionDays = "Environments.LogRetentionDays";

    /// <summary>The most environments that may run at once (PRD D7: the places of the running limit). 1 by default.</summary>
    public const string MaxRunning = "Environments.MaxRunning";

    /// <summary>The domain under which the addresses are made: <c>&lt;component&gt;-&lt;host name&gt;.&lt;root domain&gt;</c> (PRD E7).</summary>
    public const string RootDomain = "Environments.Proxy.RootDomain";

    /// <summary>The proxy's Docker network; exposed components join it.</summary>
    public const string ProxyNetwork = "Environments.Proxy.Network";

    /// <summary>The proxy's entry point of the routers.</summary>
    public const string ProxyEntryPoint = "Environments.Proxy.EntryPoint";

    /// <summary>The proxy's certificate resolver; empty when the proxy serves a default (wildcard) certificate.</summary>
    public const string ProxyCertResolver = "Environments.Proxy.CertResolver";

    /// <summary>The address of Komodo Core's API, for example <c>http://127.0.0.1:9120</c>.</summary>
    public const string KomodoAddress = "Environments.Komodo.Address";

    /// <summary>The key of Komodo's API key (a secret setting).</summary>
    public const string KomodoApiKey = "Environments.Komodo.ApiKey";

    /// <summary>The secret of Komodo's API key (a secret setting).</summary>
    public const string KomodoApiSecret = "Environments.Komodo.ApiSecret";

    /// <summary>The name or id of the Komodo server (Periphery) that runs the environments.</summary>
    public const string KomodoServer = "Environments.Komodo.Server";

    /// <summary>The git provider's domain as Komodo's configuration names it (it may carry a path, such as <c>git.example.test/scm</c>); empty takes the clone address's host.</summary>
    public const string KomodoGitProvider = "Environments.Komodo.GitProvider";

    /// <summary>The account of that git provider in Komodo's configuration whose token clones; empty clones without one.</summary>
    public const string KomodoGitAccount = "Environments.Komodo.GitAccount";

    /// <summary>The database server as Branchyard reaches it with its administrator login, for example <c>sqlserver,1433</c> (PRD D6).</summary>
    public const string DatabaseAddress = "Environments.Database.Address";

    /// <summary>The administrator login Branchyard creates databases and logins with.</summary>
    public const string DatabaseAdminUser = "Environments.Database.AdminUser";

    /// <summary>The administrator's password (a secret setting); it never reaches a rendered file.</summary>
    public const string DatabaseAdminPassword = "Environments.Database.AdminPassword";

    /// <summary>The server address inside a connection string of an environment, when it differs from <see cref="DatabaseAddress"/>; empty uses that one.</summary>
    public const string DatabaseServerForEnvironments = "Environments.Database.ServerForEnvironments";

    /// <summary>The Docker network that reaches the database server; components that use <c>{{database.connectionString}}</c> join it.</summary>
    public const string DatabaseNetwork = "Environments.Database.Network";

    /// <summary>The collation of a new database; empty takes the server's default.</summary>
    public const string DatabaseCollation = "Environments.Database.Collation";

    /// <summary>The directory on the server under which Komodo clones (an absolute path Periphery can write and Docker can build from).</summary>
    public const string KomodoCloneRoot = "Environments.Komodo.CloneRoot";
}

/// <summary>The periods of PRD E5, in workdays.</summary>
/// <param name="Default">The life of a new environment when the request names none.</param>
/// <param name="Max">The most workdays from now an expiry may be.</param>
/// <param name="Grace">The workdays a stopped environment stays before it is destroyed.</param>
public sealed record ExpirySettings(int Default, int Max, int Grace);

/// <summary>Where the use cases read the installation's settings from, so they can be tested without the settings module.</summary>
public interface IEnvironmentsConfiguration
{
    /// <summary>The most environments that may exist at once.</summary>
    Task<int> GetMaxEnvironmentsAsync(CancellationToken cancellationToken);

    /// <summary>The mount point of the data disk (PRD M2).</summary>
    Task<string> GetDataMountAsync(CancellationToken cancellationToken);

    /// <summary>The days a deployment keeps its log tail after it finished (PRD M3).</summary>
    Task<int> GetLogRetentionDaysAsync(CancellationToken cancellationToken);

    /// <summary>The most environments that may run at once (the places of PRD D7).</summary>
    Task<int> GetMaxRunningAsync(CancellationToken cancellationToken);

    /// <summary>The expiry and grace periods in workdays (PRD E5).</summary>
    Task<ExpirySettings> GetExpiryAsync(CancellationToken cancellationToken);

    /// <summary>The proxy's settings.</summary>
    Task<ProxySettings> GetProxyAsync(CancellationToken cancellationToken);

    /// <summary>The directory on the server under which the engine clones.</summary>
    Task<string> GetCloneRootAsync(CancellationToken cancellationToken);

    /// <summary>Where environments find the database server (PRD D6), or null when it is not set up.</summary>
    Task<Database.DatabaseSettings?> GetDatabaseAsync(CancellationToken cancellationToken);

    /// <summary>The collation of a new database, or empty.</summary>
    Task<string> GetDatabaseCollationAsync(CancellationToken cancellationToken);
}

/// <summary>The settings module as the source of <see cref="IEnvironmentsConfiguration"/>.</summary>
public sealed class SettingsEnvironmentsConfiguration : IEnvironmentsConfiguration
{
    private readonly ISettings _settings;

    /// <summary>Creates the configuration.</summary>
    public SettingsEnvironmentsConfiguration(ISettings settings)
    {
        ArgumentNullException.ThrowIfNull(settings);
        _settings = settings;
    }

    /// <inheritdoc />
    public async Task<int> GetMaxEnvironmentsAsync(CancellationToken cancellationToken)
    {
        var value = await _settings.GetAsync<int>(EnvironmentsSettings.MaxEnvironments, null, cancellationToken).ConfigureAwait(false);
        return value > 0 ? value : 10;
    }

    /// <inheritdoc />
    public async Task<ExpirySettings> GetExpiryAsync(CancellationToken cancellationToken)
    {
        var max = await Positive(EnvironmentsSettings.MaxExpiryWorkdays, 10, cancellationToken).ConfigureAwait(false);
        var fallback = await Positive(EnvironmentsSettings.DefaultExpiryWorkdays, 3, cancellationToken).ConfigureAwait(false);
        return new ExpirySettings(Math.Min(fallback, max), max, await Positive(EnvironmentsSettings.DestroyGraceWorkdays, 3, cancellationToken).ConfigureAwait(false));
    }

    private async Task<int> Positive(string name, int fallback, CancellationToken cancellationToken)
    {
        var value = await _settings.GetAsync<int>(name, null, cancellationToken).ConfigureAwait(false);
        return value > 0 ? value : fallback;
    }

    /// <inheritdoc />
    public async Task<string> GetDataMountAsync(CancellationToken cancellationToken)
    {
        var value = await Text(EnvironmentsSettings.DataMount, cancellationToken).ConfigureAwait(false);
        return value.Length == 0 ? "/" : value;
    }

    /// <inheritdoc />
    public Task<int> GetLogRetentionDaysAsync(CancellationToken cancellationToken) => Positive(EnvironmentsSettings.LogRetentionDays, 7, cancellationToken);

    /// <inheritdoc />
    public async Task<int> GetMaxRunningAsync(CancellationToken cancellationToken)
    {
        var value = await _settings.GetAsync<int>(EnvironmentsSettings.MaxRunning, null, cancellationToken).ConfigureAwait(false);
        return value > 0 ? value : 1;
    }

    /// <inheritdoc />
    public async Task<ProxySettings> GetProxyAsync(CancellationToken cancellationToken)
        => new(
            (await Text(EnvironmentsSettings.RootDomain, cancellationToken).ConfigureAwait(false)).ToLowerInvariant(),
            await Text(EnvironmentsSettings.ProxyNetwork, cancellationToken).ConfigureAwait(false),
            await Text(EnvironmentsSettings.ProxyEntryPoint, cancellationToken).ConfigureAwait(false),
            await Text(EnvironmentsSettings.ProxyCertResolver, cancellationToken).ConfigureAwait(false));

    /// <inheritdoc />
    public Task<string> GetCloneRootAsync(CancellationToken cancellationToken) => Text(EnvironmentsSettings.KomodoCloneRoot, cancellationToken);

    /// <inheritdoc />
    public async Task<Database.DatabaseSettings?> GetDatabaseAsync(CancellationToken cancellationToken)
    {
        var server = await Text(EnvironmentsSettings.DatabaseServerForEnvironments, cancellationToken).ConfigureAwait(false);
        if (server.Length == 0)
        {
            server = await Text(EnvironmentsSettings.DatabaseAddress, cancellationToken).ConfigureAwait(false);
        }

        var network = await Text(EnvironmentsSettings.DatabaseNetwork, cancellationToken).ConfigureAwait(false);
        return server.Length == 0 || network.Length == 0 ? null : new Database.DatabaseSettings(server, network);
    }

    /// <inheritdoc />
    public Task<string> GetDatabaseCollationAsync(CancellationToken cancellationToken) => Text(EnvironmentsSettings.DatabaseCollation, cancellationToken);

    private async Task<string> Text(string name, CancellationToken cancellationToken)
        => (await _settings.GetAsync<string>(name, null, cancellationToken).ConfigureAwait(false)).Trim();
}
