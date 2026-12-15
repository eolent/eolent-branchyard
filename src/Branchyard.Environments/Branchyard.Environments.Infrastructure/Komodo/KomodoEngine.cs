using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json.Nodes;
using System.Threading;
using System.Threading.Tasks;
using Branchyard.Environments.Application;
using Branchyard.Environments.Application.Engine;
using Branchyard.Environments.Domain;
using Eolent.Kernel.Settings;

namespace Branchyard.Environments.Infrastructure.Komodo;

/// <summary>What the engine reads from the settings for one call.</summary>
/// <param name="Connection">Where Komodo is and the API key.</param>
/// <param name="Server">The name or id of the Komodo server that runs the environments.</param>
/// <param name="GitProvider">The git provider's domain as Komodo's configuration names it, or empty.</param>
/// <param name="GitAccount">The git account Komodo clones with, or empty.</param>
public sealed record KomodoOptions(KomodoConnection Connection, string Server, string GitProvider, string GitAccount);

/// <summary>Reads <see cref="KomodoOptions"/>; replaced in tests.</summary>
public interface IKomodoOptionsSource
{
    /// <summary>The options, or an <see cref="EngineException"/> with <c>Environments.Engine.NotConfigured</c> naming what is missing.</summary>
    Task<KomodoOptions> GetAsync(CancellationToken cancellationToken);
}

/// <summary>The settings module as the source of <see cref="KomodoOptions"/>: an address, a server and the key in two secret settings.</summary>
public sealed class SettingsKomodoOptionsSource : IKomodoOptionsSource
{
    private readonly ISettings _settings;

    /// <summary>Creates the source.</summary>
    public SettingsKomodoOptionsSource(ISettings settings)
    {
        ArgumentNullException.ThrowIfNull(settings);
        _settings = settings;
    }

    /// <inheritdoc />
    public async Task<KomodoOptions> GetAsync(CancellationToken cancellationToken)
    {
        var address = await Text(EnvironmentsSettings.KomodoAddress, cancellationToken).ConfigureAwait(false);
        var key = await Text(EnvironmentsSettings.KomodoApiKey, cancellationToken).ConfigureAwait(false);
        var secret = await Text(EnvironmentsSettings.KomodoApiSecret, cancellationToken).ConfigureAwait(false);
        var server = await Text(EnvironmentsSettings.KomodoServer, cancellationToken).ConfigureAwait(false);
        var missing = new List<string>();
        if (!Uri.TryCreate(address, UriKind.Absolute, out var uri) || (uri.Scheme != Uri.UriSchemeHttp && uri.Scheme != Uri.UriSchemeHttps))
        {
            missing.Add(EnvironmentsSettings.KomodoAddress);
        }

        if (key.Length == 0)
        {
            missing.Add(EnvironmentsSettings.KomodoApiKey);
        }

        if (secret.Length == 0)
        {
            missing.Add(EnvironmentsSettings.KomodoApiSecret);
        }

        if (server.Length == 0)
        {
            missing.Add(EnvironmentsSettings.KomodoServer);
        }

        if (missing.Count > 0)
        {
            throw new EngineException("Environments.Engine.NotConfigured", "Set the settings " + string.Join(", ", missing) + ".");
        }

        return new KomodoOptions(
            new KomodoConnection(uri!, key, secret),
            server,
            await Text(EnvironmentsSettings.KomodoGitProvider, cancellationToken).ConfigureAwait(false),
            await Text(EnvironmentsSettings.KomodoGitAccount, cancellationToken).ConfigureAwait(false));
    }

    // The settings are tenant-scoped (module.json; the architecture test Every_setting_of_the_modules_can_be_set_in_a_single_deployment): read in the current tenant's context, never SettingContext.Global.
    private async Task<string> Text(string name, CancellationToken cancellationToken)
        => (await _settings.GetAsync<string>(name, null, cancellationToken).ConfigureAwait(false)).Trim();
}

/// <summary>
/// The engine adapter for Komodo (module map section 5). Per built component a Komodo Repo cloned at its commit into the directory the rendering builds from; one Stack per environment whose Compose file
/// is the rendering itself (<c>file_contents</c>, built with <c>run_build</c>); then <c>DeployStack</c>. Stop is <c>StopStack</c>. Destroy is <c>DestroyStack</c>, then the Stack and the Repos are deleted. Every execute answers at once
/// with an update in progress, which is read again with <c>GetUpdate</c> until it is complete.
/// </summary>
public sealed class KomodoEngine : IEnvironmentEngine
{
    private readonly KomodoClient _client;
    private readonly IKomodoOptionsSource _options;
    private readonly Func<TimeSpan, CancellationToken, Task> _delay;

    /// <summary>Creates the engine.</summary>
    public KomodoEngine(KomodoClient client, IKomodoOptionsSource options)
        : this(client, options, static (wait, token) => Task.Delay(wait, token))
    {
    }

    /// <summary>Creates the engine with a delay of the caller's (tests wait for nothing).</summary>
    public KomodoEngine(KomodoClient client, IKomodoOptionsSource options, Func<TimeSpan, CancellationToken, Task> delay)
    {
        ArgumentNullException.ThrowIfNull(client);
        ArgumentNullException.ThrowIfNull(options);
        ArgumentNullException.ThrowIfNull(delay);
        (_client, _options, _delay) = (client, options, delay);
    }

    /// <inheritdoc />
    public async Task<EngineOutcome> DeployAsync(EngineDeployment deployment, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(deployment);
        var options = await _options.GetAsync(cancellationToken).ConfigureAwait(false);
        var serverId = await ServerIdAsync(options, cancellationToken).ConfigureAwait(false);
        foreach (var clone in deployment.Clones)
        {
            var (provider, repo, https) = GitAddress(clone.CloneUrl, options.GitProvider);
            var config = new JsonObject
            {
                ["server_id"] = serverId,
                ["git_provider"] = provider,
                ["git_https"] = https,
                ["git_account"] = options.GitAccount,
                ["repo"] = repo,
                ["branch"] = clone.Branch,
                ["commit"] = clone.Commit,
                ["path"] = clone.Directory,
            };
            await UpsertAsync(options, "Repo", clone.Name, config, cancellationToken).ConfigureAwait(false);
            var cloned = await ExecuteAsync(options, "CloneRepo", new JsonObject { ["repo"] = clone.Name }, cancellationToken).ConfigureAwait(false);
            if (KomodoClient.Bool(cloned, "success") != true)
            {
                return new EngineOutcome(false, "Environments.Engine.CloneFailed", $"The clone of {clone.Name} at {clone.Commit} failed: " + KomodoClient.FailureOf(cloned), KomodoClient.IdOf(cloned), KomodoClient.LogOf(cloned));
            }
        }

        var stack = new JsonObject
        {
            ["server_id"] = serverId,
            ["files_on_host"] = false,
            ["file_contents"] = deployment.ComposeText,
            ["run_build"] = true,
            ["project_name"] = deployment.StackName,

            // A one-time step has exited once it is done; Komodo counts a stack with exited and running containers as unhealthy unless the exited ones are ignored.
            // A failed step stays visible: GetStateAsync reads the exit codes of the one-time services itself.
            ["ignore_services"] = OneTimeServices(deployment.OneTimeServices),
        };
        await UpsertAsync(options, "Stack", deployment.StackName, stack, cancellationToken).ConfigureAwait(false);
        var deployed = await ExecuteAsync(options, "DeployStack", new JsonObject { ["stack"] = deployment.StackName }, cancellationToken).ConfigureAwait(false);
        return KomodoClient.Bool(deployed, "success") == true
            ? new EngineOutcome(true, null, null, KomodoClient.IdOf(deployed), KomodoClient.LogOf(deployed))
            : new EngineOutcome(false, "Environments.Engine.DeployFailed", "The build or the start failed: " + KomodoClient.FailureOf(deployed), KomodoClient.IdOf(deployed), KomodoClient.LogOf(deployed));
    }

    /// <inheritdoc />
    public async Task<EngineInventory> ListAsync(CancellationToken cancellationToken)
    {
        var options = await _options.GetAsync(cancellationToken).ConfigureAwait(false);
        var stacks = await _client.CallAsync(options.Connection, "read", "ListStacks", new JsonObject(), cancellationToken).ConfigureAwait(false);
        var repos = await _client.CallAsync(options.Connection, "read", "ListRepos", new JsonObject(), cancellationToken).ConfigureAwait(false);
        return new EngineInventory(NamesUnderPrefix(stacks, "stacks"), NamesUnderPrefix(repos, "repositories"));
    }

    /// <inheritdoc />
    public async Task PruneAsync(CancellationToken cancellationToken)
    {
        var options = await _options.GetAsync(cancellationToken).ConfigureAwait(false);
        foreach (var request in new[] { "PruneImages", "PruneBuildx" })
        {
            var pruned = await ExecuteAsync(options, request, new JsonObject { ["server"] = options.Server }, cancellationToken).ConfigureAwait(false);
            if (KomodoClient.Bool(pruned, "success") != true)
            {
                throw new EngineException("Environments.Engine.PruneFailed", $"{request} did not complete: " + KomodoClient.FailureOf(pruned));
            }
        }
    }

    /// <inheritdoc />
    public async Task<IReadOnlyList<EngineDisk>> DisksAsync(CancellationToken cancellationToken)
    {
        var options = await _options.GetAsync(cancellationToken).ConfigureAwait(false);
        var stats = await _client.CallAsync(options.Connection, "read", "GetSystemStats", new JsonObject { ["server"] = options.Server }, cancellationToken).ConfigureAwait(false);
        if (stats is not JsonObject item || item["disks"] is not JsonArray disks)
        {
            throw new EngineException("Environments.Engine.UnsupportedAnswer", "Komodo's system stats name no disks.");
        }

        var result = disks.OfType<JsonObject>().Select(static d => new EngineDisk(KomodoClient.Text(d, "mount") ?? string.Empty, KomodoClient.Number(d, "used_gb"), KomodoClient.Number(d, "total_gb"))).ToList();

        // A disk without a size cannot be measured: that is an answer this code does not understand, not a disk at 0 %.
        return result.Any(static d => d.TotalGb <= 0) ? throw new EngineException("Environments.Engine.UnsupportedAnswer", "Komodo's system stats name a disk without a size.") : result;
    }

    private static List<string> NamesUnderPrefix(JsonNode? list, string what)
    {
        // An answer that is not a list must not read as an engine with nothing in it: every deployed environment would be reported missing.
        if (list is not JsonArray items)
        {
            throw new EngineException("Environments.Engine.UnsupportedAnswer", $"Komodo's list of the {what} is not a list.");
        }

        return [.. items.OfType<JsonObject>().Select(static i => KomodoClient.Text(i, "name")).OfType<string>().Where(static n => n.StartsWith(EnvironmentService.EngineNamePrefix, StringComparison.Ordinal)).Order(StringComparer.Ordinal)];
    }

    private static JsonArray OneTimeServices(IReadOnlyList<string> names)
    {
        var array = new JsonArray();
        foreach (var name in names)
        {
            array.Add(name);
        }

        return array;
    }

    /// <inheritdoc />
    public async Task StopAsync(string stackName, CancellationToken cancellationToken)
    {
        var options = await _options.GetAsync(cancellationToken).ConfigureAwait(false);
        if (await FindAsync(options, "Stack", stackName, cancellationToken).ConfigureAwait(false) is null)
        {
            return;
        }

        var stopped = await ExecuteAsync(options, "StopStack", new JsonObject { ["stack"] = stackName }, cancellationToken).ConfigureAwait(false);
        if (KomodoClient.Bool(stopped, "success") != true)
        {
            throw new EngineException("Environments.Engine.StopFailed", "The containers could not be stopped: " + KomodoClient.FailureOf(stopped));
        }
    }

    /// <inheritdoc />
    public async Task DestroyAsync(string stackName, IReadOnlyList<string> cloneNames, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(cloneNames);
        var options = await _options.GetAsync(cancellationToken).ConfigureAwait(false);
        if (await FindAsync(options, "Stack", stackName, cancellationToken).ConfigureAwait(false) is not null)
        {
            var destroyed = await ExecuteAsync(options, "DestroyStack", new JsonObject { ["stack"] = stackName, ["remove_orphans"] = true }, cancellationToken).ConfigureAwait(false);
            if (KomodoClient.Bool(destroyed, "success") != true)
            {
                throw new EngineException("Environments.Engine.DestroyFailed", "The containers could not be removed: " + KomodoClient.FailureOf(destroyed));
            }

            await _client.CallAsync(options.Connection, "write", "DeleteStack", new JsonObject { ["id"] = stackName }, cancellationToken).ConfigureAwait(false);
        }

        foreach (var name in cloneNames)
        {
            if (await FindAsync(options, "Repo", name, cancellationToken).ConfigureAwait(false) is not null)
            {
                await _client.CallAsync(options.Connection, "write", "DeleteRepo", new JsonObject { ["id"] = name }, cancellationToken).ConfigureAwait(false);
            }
        }
    }

    /// <inheritdoc />
    public async Task<string> GetStateAsync(string stackName, IReadOnlyList<string> oneTimeServices, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(oneTimeServices);
        var options = await _options.GetAsync(cancellationToken).ConfigureAwait(false);
        var list = await _client.CallAsync(options.Connection, "read", "ListStacks", KomodoClient.NamesQuery(stackName), cancellationToken).ConfigureAwait(false);
        var item = KomodoClient.ItemByName(list, stackName);
        var state = item is null ? ObservedStates.Unknown : StateOf(KomodoClient.Text(item["info"], "state"));
        if (state != ObservedStates.Running || oneTimeServices.Count == 0)
        {
            return state;
        }

        // The one-time services are ignored by the stack's state (DeployAsync), so a failed one is looked for here: one that nothing waits for would leave the rest running.
        // Only for a stack that runs and has such steps. A failed read is an engine error like a failed ListStacks: the observation keeps the last state and gets a note.
        var services = await _client.CallAsync(options.Connection, "read", "ListStackServices", new JsonObject { ["stack"] = stackName }, cancellationToken).ConfigureAwait(false);
        if (services is not JsonArray all)
        {
            throw new EngineException("Environments.Engine.UnsupportedAnswer", $"Komodo's list of the services of '{stackName}' is not a list.");
        }

        return AnyFailed(all, oneTimeServices) ? ObservedStates.Degraded : state;
    }

    /// <summary>Whether one of the one-time services has a container that exited with a code other than 0 (Docker's status "Exited (1) 2 minutes ago").</summary>
    public static bool AnyFailed(JsonArray services, IReadOnlyList<string> oneTimeServices)
    {
        ArgumentNullException.ThrowIfNull(services);
        ArgumentNullException.ThrowIfNull(oneTimeServices);
        foreach (var node in services)
        {
            var name = KomodoClient.Text(node, "service");
            var status = KomodoClient.Text(node?["container"], "status");
            if (name is null || status is null || !Contains(oneTimeServices, name) || !status.StartsWith("Exited (", StringComparison.Ordinal))
            {
                continue;
            }

            var end = status.IndexOf(')', StringComparison.Ordinal);
            if (end > 8 && status[8..end] != "0")
            {
                return true;
            }
        }

        return false;
    }

    private static bool Contains(IReadOnlyList<string> names, string name)
    {
        foreach (var candidate in names)
        {
            if (string.Equals(candidate, name, StringComparison.Ordinal))
            {
                return true;
            }
        }

        return false;
    }

    /// <summary>Komodo's stack state (<c>StackState</c>) as an observed state of the environment.</summary>
    public static string StateOf(string? state) => state switch
    {
        "running" => ObservedStates.Running,
        "deploying" => ObservedStates.Creating,
        "unhealthy" or "restarting" => ObservedStates.Degraded,
        "stopped" or "paused" or "down" or "created" or "dead" or "removing" => ObservedStates.Stopped,
        _ => ObservedStates.Unknown,
    };

    /// <summary>
    /// The git provider, the repository path and https for a clone address. With a provider setting (which may carry a path, such as <c>git.example.test/scm</c>), the address must start with it and the rest is the
    /// repository; without one the provider is the address's host (and port) and the repository its path. A trailing <c>.git</c> is dropped: Komodo adds it back.
    /// </summary>
    public static (string Provider, string Repo, bool Https) GitAddress(string cloneUrl, string providerSetting)
    {
        if (!Uri.TryCreate(cloneUrl, UriKind.Absolute, out var uri) || (uri.Scheme != Uri.UriSchemeHttps && uri.Scheme != Uri.UriSchemeHttp))
        {
            throw new EngineException("Environments.Engine.BadCloneAddress", $"The clone address '{cloneUrl}' is not an http or https address; Komodo clones over http(s) only.");
        }

        var https = uri.Scheme == Uri.UriSchemeHttps;
        var path = uri.AbsolutePath.Trim('/');
        if (path.EndsWith(".git", StringComparison.OrdinalIgnoreCase))
        {
            path = path[..^4];
        }

        var provider = providerSetting.Trim().TrimEnd('/');
        if (provider.Length == 0)
        {
            return (uri.Authority, path, https);
        }

        var full = uri.Authority + "/" + path;
        return full.StartsWith(provider + "/", StringComparison.OrdinalIgnoreCase) && full.Length > provider.Length + 1
            ? (provider, full[(provider.Length + 1)..], https)
            : throw new EngineException("Environments.Engine.BadCloneAddress", $"The clone address '{cloneUrl}' does not start with the git provider '{provider}' of the setting {EnvironmentsSettings.KomodoGitProvider}.");
    }

    private async Task<string> ServerIdAsync(KomodoOptions options, CancellationToken cancellationToken)
    {
        var server = await _client.CallAsync(options.Connection, "read", "GetServer", new JsonObject { ["server"] = options.Server }, cancellationToken).ConfigureAwait(false);
        return KomodoClient.IdOf(server) ?? throw new EngineException("Environments.Engine.UnsupportedAnswer", $"Komodo's answer for the server '{options.Server}' has no id.");
    }

    private async Task<string?> FindAsync(KomodoOptions options, string resource, string name, CancellationToken cancellationToken)
    {
        var list = await _client.CallAsync(options.Connection, "read", "List" + resource + "s", KomodoClient.NamesQuery(name), cancellationToken).ConfigureAwait(false);
        return KomodoClient.FindByName(list, name);
    }

    private async Task UpsertAsync(KomodoOptions options, string resource, string name, JsonObject config, CancellationToken cancellationToken)
    {
        var id = await FindAsync(options, resource, name, cancellationToken).ConfigureAwait(false);
        var parameters = id is null
            ? new JsonObject { ["name"] = name, ["config"] = config }
            : new JsonObject { ["id"] = id, ["config"] = config };
        await _client.CallAsync(options.Connection, "write", (id is null ? "Create" : "Update") + resource, parameters, cancellationToken).ConfigureAwait(false);
    }

    // An execute answers with an update; until its status is Complete it is read again (after 1 s, then every 3 s). The job's timeout bounds the wait.
    private async Task<JsonNode?> ExecuteAsync(KomodoOptions options, string request, JsonObject parameters, CancellationToken cancellationToken)
    {
        var update = await _client.CallAsync(options.Connection, "execute", request, parameters, cancellationToken).ConfigureAwait(false);
        var id = KomodoClient.IdOf(update) ?? throw new EngineException("Environments.Engine.UnsupportedAnswer", $"Komodo's answer to {request} names no update.");
        var wait = TimeSpan.FromSeconds(1);
        while (KomodoClient.Text(update, "status") != KomodoClient.UpdateComplete)
        {
            await _delay(wait, cancellationToken).ConfigureAwait(false);
            wait = TimeSpan.FromSeconds(3);
            update = await _client.CallAsync(options.Connection, "read", "GetUpdate", new JsonObject { ["id"] = id }, cancellationToken).ConfigureAwait(false);
        }

        return update;
    }
}
