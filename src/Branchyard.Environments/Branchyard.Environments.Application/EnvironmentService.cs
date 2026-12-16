using System;
using System.Collections.Generic;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using Branchyard.Environments.Application.Rendering;
using Branchyard.Environments.Contracts;
using Branchyard.Environments.Domain;
using Branchyard.Sources.Contracts;
using Branchyard.Templates.Contracts;
using Eolent.Kernel.Authorization;
using Eolent.Kernel.Errors;
using Eolent.Kernel.Identifiers;
using Eolent.Kernel.Outbox;
using Eolent.Kernel.Persistence;
using Eolent.Kernel.Validation;
using Environment = Branchyard.Environments.Domain.Environment;

namespace Branchyard.Environments.Application;

/// <summary>A template version that can be deployed, with what the New environment form needs.</summary>
/// <param name="TemplateId">The template.</param>
/// <param name="TemplateName">Its name.</param>
/// <param name="VersionId">The published version.</param>
/// <param name="VersionNumber">Its number.</param>
/// <param name="FreeHostNames">The host names of the template's pool that no living environment holds, in pool order.</param>
/// <param name="Components">The components, in start order.</param>
public sealed record DeployOption(Guid TemplateId, string TemplateName, Guid VersionId, int VersionNumber, IReadOnlyList<string> FreeHostNames, IReadOnlyList<DeployOptionComponent> Components);

/// <summary>A component of a <see cref="DeployOption"/>.</summary>
/// <param name="Name">Its name.</param>
/// <param name="Kind"><c>build</c> or <c>image</c>; only a build component has a slot (PRD L1).</param>
/// <param name="ProjectId">The project a build component is built from.</param>
/// <param name="ProjectKey">Its key.</param>
/// <param name="DefaultBranch">The project's default branch, when known.</param>
/// <param name="IsExposed">Whether it has an address.</param>
public sealed record DeployOptionComponent(string Name, string Kind, Guid? ProjectId, string? ProjectKey, string? DefaultBranch, bool IsExposed);

/// <summary>
/// The use cases of environments (PRD E1, E2, E3, E6, E7, L1 to L3, D1, D2, X1) in the first build: create and deploy, deploy again, destroy, read. The work at the engine is done by <see cref="EnvironmentWorker"/>
/// (the job <c>Environments.Work</c>, every minute), never inside a request: a deployment that is asked for waits at most a minute for it.
/// </summary>
public sealed partial class EnvironmentService : IEnvironmentLookup
{
    /// <summary>The permission to change anyone's environment (PRD E3).</summary>
    public const string ChangeAny = "Environments.Environments.ChangeAny";

    /// <summary>The permission to keep an environment running without an expiry (PRD E9).</summary>
    public const string Keep = "Environments.Environments.Keep";

    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);

    private readonly IEnvironmentStore _store;
    private readonly IUnitOfWork _unit;
    private readonly IIdGenerator _ids;
    private readonly TimeProvider _time;
    private readonly ITemplateLookup _templates;
    private readonly ITemplateVersionLookup _versions;
    private readonly IProjectLookup _projects;
    private readonly IPullRequestLookup _pullRequests;
    private readonly IBranchLookup _branches;
    private readonly IEnvironmentsConfiguration _configuration;
    private readonly IEnvironmentSecrets _secrets;
    private readonly ICallerAccessor _caller;
    private readonly IPermissionChecker _permissions;
    private readonly IOutbox _outbox;

    /// <summary>Creates the service.</summary>
    public EnvironmentService(
        IEnvironmentStore store,
        IUnitOfWork unit,
        IIdGenerator ids,
        TimeProvider time,
        ITemplateLookup templates,
        ITemplateVersionLookup versions,
        IProjectLookup projects,
        IPullRequestLookup pullRequests,
        IBranchLookup branches,
        IEnvironmentsConfiguration configuration,
        IEnvironmentSecrets secrets,
        ICallerAccessor caller,
        IPermissionChecker permissions,
        IOutbox outbox)
    {
        _store = store ?? throw new ArgumentNullException(nameof(store));
        _unit = unit ?? throw new ArgumentNullException(nameof(unit));
        _ids = ids ?? throw new ArgumentNullException(nameof(ids));
        _time = time ?? throw new ArgumentNullException(nameof(time));
        _templates = templates ?? throw new ArgumentNullException(nameof(templates));
        _versions = versions ?? throw new ArgumentNullException(nameof(versions));
        _projects = projects ?? throw new ArgumentNullException(nameof(projects));
        _pullRequests = pullRequests ?? throw new ArgumentNullException(nameof(pullRequests));
        _branches = branches ?? throw new ArgumentNullException(nameof(branches));
        _configuration = configuration ?? throw new ArgumentNullException(nameof(configuration));
        _secrets = secrets ?? throw new ArgumentNullException(nameof(secrets));
        _caller = caller ?? throw new ArgumentNullException(nameof(caller));
        _permissions = permissions ?? throw new ArgumentNullException(nameof(permissions));
        _outbox = outbox ?? throw new ArgumentNullException(nameof(outbox));
    }

    /// <summary>The slots a deployment used, from its stored JSON.</summary>
    public static IReadOnlyList<DeploymentSlot> SlotsOf(Deployment deployment)
    {
        ArgumentNullException.ThrowIfNull(deployment);
        return JsonSerializer.Deserialize<List<DeploymentSlot>>(deployment.SlotsJson, Json) ?? [];
    }

    /// <summary>The definition an environment runs, from its snapshot.</summary>
    public static VersionDefinition DefinitionOf(Environment environment)
    {
        ArgumentNullException.ThrowIfNull(environment);
        return JsonSerializer.Deserialize<VersionDefinition>(environment.DefinitionSnapshot, Json) ?? throw new InvalidOperationException("The definition snapshot of the environment cannot be read.");
    }

    /// <summary>The start of every name Branchyard gives the engine (stacks and clones): what is under it is Branchyard's to report on (PRD M1).</summary>
    public const string EngineNamePrefix = "by-";

    /// <summary>The engine's name of the clone of a component.</summary>
    public static string CloneName(Environment environment, string component)
    {
        ArgumentNullException.ThrowIfNull(environment);
        return environment.EngineStackName + "-" + component;
    }

    /// <summary>The template versions a new environment can be made from, with their free host names (PRD E1, E2).</summary>
    public async Task<IReadOnlyList<DeployOption>> OptionsAsync(CancellationToken cancellationToken)
    {
        var templates = await _templates.SearchAsync(string.Empty, ITemplateLookup.MaxItems, cancellationToken).ConfigureAwait(false);
        var held = (await _store.LivingAsync(cancellationToken).ConfigureAwait(false)).Select(static e => e.HostName).ToHashSet(StringComparer.Ordinal);
        var options = new List<DeployOption>();
        foreach (var template in templates.Where(static t => t.State == "active").OrderBy(static t => t.Name, StringComparer.OrdinalIgnoreCase))
        {
            var versions = await _versions.ListPublishedAsync(template.Id, cancellationToken).ConfigureAwait(false);
            if (versions.Count == 0)
            {
                continue;
            }

            var pool = await _templates.GetHostNamesAsync(template.Id, cancellationToken).ConfigureAwait(false) ?? [];
            var free = pool.Where(h => !held.Contains(h)).ToList();
            foreach (var version in versions)
            {
                var components = new List<DeployOptionComponent>();
                foreach (var component in version.Definition.Components)
                {
                    var project = component.ProjectId is { } projectId ? await _projects.GetAsync(projectId, cancellationToken).ConfigureAwait(false) : null;
                    components.Add(new DeployOptionComponent(component.Name, component.Kind, component.ProjectId, component.ProjectKey, project?.DefaultBranch, component.IsExposed));
                }

                options.Add(new DeployOption(template.Id, template.Name, version.Id, version.Number, free, components));
            }
        }

        return options;
    }

    /// <summary>Creates an environment from a published version and queues its first deployment (PRD E1, E2, L1, L2, D1).</summary>
    public async Task<(Environment Environment, Deployment Deployment)> CreateAsync(CreateEnvironment request, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);
        new CreateEnvironmentValidator().Validate(request).ThrowIfInvalid();
        var caller = request.KeepReason is null ? RequireCaller() : await RequireKeepAsync(cancellationToken).ConfigureAwait(false);

        var version = await _versions.GetAsync(request.TemplateVersionId, cancellationToken).ConfigureAwait(false);
        if (version is null || version.State != TemplateVersionStates.Published)
        {
            throw EolentException.Of("Environments.Environments.VersionNotOffered", 422);
        }

        var template = await _templates.GetAsync(version.TemplateId, cancellationToken).ConfigureAwait(false);
        if (template is null || template.State != "active")
        {
            throw EolentException.Of("Environments.Environments.VersionNotOffered", 422);
        }

        var living = await _store.LivingAsync(cancellationToken).ConfigureAwait(false);
        var max = await _configuration.GetMaxEnvironmentsAsync(cancellationToken).ConfigureAwait(false);
        if (living.Count >= max)
        {
            throw EolentException.Of("Environments.Environments.LimitReached", 409, ("max", max), ("names", string.Join(", ", living.Select(static e => e.Name))));
        }

        var name = request.Name.Trim();
        var nameKey = ComparisonKey.Of(name);
        if (living.Any(e => e.NameKey == nameKey))
        {
            throw EolentException.Of("Environments.Environments.NameTaken", 409);
        }

        var hostName = await ChooseHostNameAsync(template.Id, request.HostName, living, cancellationToken).ConfigureAwait(false);
        var slots = await ResolveAsync(version.Definition, request.Components ?? [], [], cancellationToken).ConfigureAwait(false);

        var now = _time.GetUtcNow();
        var expiry = await _configuration.GetExpiryAsync(cancellationToken).ConfigureAwait(false);
        var life = request.ExpiryWorkdays ?? expiry.Default;
        if (life > expiry.Max)
        {
            throw EolentException.Of("Environments.Environments.ExpiryTooFar", 422, ("max", expiry.Max));
        }

        var snapshot = JsonSerializer.Serialize(version.Definition, Json);
        var environment = new Environment
        {
            Id = _ids.NewId(),
            Name = name,
            NameKey = nameKey,
            HostName = hostName,
            TemplateId = template.Id,
            TemplateVersionId = version.Id,
            TemplateName = template.Name,
            TemplateVersionNumber = version.Number,
            OwnerSubject = caller.Id.ToString(),
            WantedState = WantedStates.Running,
            ExpiresAt = Workdays.Add(now, life),
            ObservedState = ObservedStates.Creating,
            DefinitionSnapshot = snapshot,
            DefinitionDigest = Digest(snapshot),
            EngineStackName = EngineNamePrefix + hostName,
            CreatedAt = now,
            UpdatedAt = now,
        };
        if (request.KeepReason is { } keepReason)
        {
            MarkKept(environment, caller, keepReason, now);
        }

        var secretNames = ComposeRenderer.SecretNames(version.Definition);
        var generated = secretNames.ToDictionary(static n => n, static _ => GeneratedSecrets.New(), StringComparer.Ordinal);
        if (version.Definition.DatabaseEngine == "sqlserver")
        {
            // PRD D6: the environment's own database and login, named from the template's pattern and the host name; the login's password is one of its secrets (D5).
            environment.DatabaseName = DatabaseNameOf(version.Definition.DatabaseNamePattern, hostName);
            environment.DatabaseLogin = DatabaseLoginOf(hostName);
            generated[ComposeRenderer.DatabasePasswordSecret] = GeneratedSecrets.NewDatabasePassword();
        }

        if (generated.Count > 0)
        {
            environment.ProtectedSecret = _secrets.Protect(environment.Id, generated);
        }

        var deployment = NewDeployment(environment, 1, DeploymentReasons.Create, caller.Id.ToString(), slots, now);
        deployment.WaitingFor = DeploymentWaits.Capacity; // PRD D7: a create takes a place only when the worker grants one
        _store.Add(environment);
        _store.Add(deployment);
        EnvironmentsEvents.Publish(_outbox, EnvironmentsEvents.EnvironmentCreated, environment);
        await _unit.CommitAsync(cancellationToken).ConfigureAwait(false);
        return (environment, deployment);
    }

    /// <summary>The database name of an environment: the template's pattern with the host name in place of <c>{{env}}</c> (templates PRD C8).</summary>
    public static string DatabaseNameOf(string? pattern, string hostName)
    {
        var name = EnvPlaceholder().Replace(pattern ?? string.Empty, hostName);
        return name.Length is >= 1 and <= 100 ? name : throw EolentException.Of("Environments.Environments.DatabaseNameInvalid", 422);
    }

    /// <summary>The environment's own login at the database server, derived from its host name (ERD "databaseLogin").</summary>
    public static string DatabaseLoginOf(string hostName) => "by_" + hostName;

    [GeneratedRegex(@"\{\{\s*env\s*\}\}", RegexOptions.CultureInvariant)]
    private static partial Regex EnvPlaceholder();

    /// <summary>Queues another deployment of a living environment with the refs of the last one, resolved anew, or with other ones (PRD L5, D1).</summary>
    public async Task<Deployment> RedeployAsync(Environment environment, RedeployEnvironment request, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(environment);
        ArgumentNullException.ThrowIfNull(request);
        new RedeployEnvironmentValidator().Validate(request).ThrowIfInvalid();
        var caller = await RequireChangeAsync(environment, cancellationToken).ConfigureAwait(false);
        if (environment.WantedState != WantedStates.Running)
        {
            throw EolentException.Of(environment.WantedState == WantedStates.Stopped ? "Environments.Environments.Stopped" : "Environments.Environments.Destroyed", 409);
        }

        var deployments = await _store.DeploymentsAsync(environment.Id, cancellationToken).ConfigureAwait(false);
        if (deployments.Any(static d => d.State == DeploymentStates.Queued))
        {
            throw EolentException.Of("Environments.Environments.DeploymentWaiting", 409);
        }

        var previous = deployments.Count > 0 ? SlotsOf(deployments[0]) : [];
        var slots = await ResolveAsync(DefinitionOf(environment), request.Components ?? [], previous, cancellationToken).ConfigureAwait(false);
        var now = _time.GetUtcNow();
        var deployment = NewDeployment(environment, (deployments.Count > 0 ? deployments.Max(static d => d.Sequence) : 0) + 1, DeploymentReasons.Redeploy, caller.Id.ToString(), slots, now);
        _store.Add(deployment);
        environment.UpdatedAt = now;
        await _unit.CommitAsync(cancellationToken).ConfigureAwait(false);
        return deployment;
    }

    /// <summary>
    /// Stops an environment (PRD E6): it is wanted stopped at once, a waiting deployment is cancelled, and the worker stops its containers; its data, database and host name stay. It keeps its place of the
    /// running limit until the engine confirms (ERD section 5). Stopping a stopped environment changes nothing.
    /// </summary>
    public async Task StopAsync(Environment environment, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(environment);
        await RequireChangeAsync(environment, cancellationToken).ConfigureAwait(false);
        if (environment.WantedState == WantedStates.Destroyed)
        {
            throw EolentException.Of("Environments.Environments.Destroyed", 409);
        }

        if (environment.WantedState == WantedStates.Stopped)
        {
            return;
        }

        await StopNowAsync(environment, cancellationToken).ConfigureAwait(false);
        await _unit.CommitAsync(cancellationToken).ConfigureAwait(false);
    }

    /// <summary>The record's side of a stop, shared with the worker's stop of a failed first deployment (PRD D3). It saves nothing.</summary>
    public async Task StopNowAsync(Environment environment, CancellationToken cancellationToken)
    {
        var now = _time.GetUtcNow();
        environment.WantedState = WantedStates.Stopped;
        environment.StoppedAt = now;
        environment.UpdatedAt = now;
        foreach (var waiting in (await _store.DeploymentsAsync(environment.Id, cancellationToken).ConfigureAwait(false)).Where(static d => d.State == DeploymentStates.Queued))
        {
            waiting.State = DeploymentStates.Cancelled;
            waiting.WaitingFor = null;
            waiting.FinishedAt = now;
            waiting.UpdatedAt = now;
        }
    }

    /// <summary>
    /// Starts a stopped environment (PRD E6, L5): it is wanted running and a deployment brings it back with the refs of the last one resolved anew, or with other ones. It needs a place of the running limit:
    /// the deployment waits for capacity until the worker grants one (PRD D7), in the order of the requests.
    /// </summary>
    public async Task<Deployment> StartAsync(Environment environment, StartEnvironment request, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(environment);
        ArgumentNullException.ThrowIfNull(request);
        new StartEnvironmentValidator().Validate(request).ThrowIfInvalid();
        var caller = await RequireChangeAsync(environment, cancellationToken).ConfigureAwait(false);
        if (environment.WantedState != WantedStates.Stopped)
        {
            throw EolentException.Of(environment.WantedState == WantedStates.Destroyed ? "Environments.Environments.Destroyed" : "Environments.Environments.NotStopped", 409);
        }

        var deployments = await _store.DeploymentsAsync(environment.Id, cancellationToken).ConfigureAwait(false);
        var previous = deployments.Count > 0 ? SlotsOf(deployments[0]) : [];
        var slots = await ResolveAsync(DefinitionOf(environment), request.Components ?? [], previous, cancellationToken).ConfigureAwait(false);
        var now = _time.GetUtcNow();
        var deployment = NewDeployment(environment, (deployments.Count > 0 ? deployments.Max(static d => d.Sequence) : 0) + 1, DeploymentReasons.Start, caller.Id.ToString(), slots, now);
        deployment.WaitingFor = DeploymentWaits.Capacity; // PRD D7: a start takes a place only when the worker grants one
        _store.Add(deployment);
        environment.WantedState = WantedStates.Running;
        environment.StoppedAt = null;
        if (environment.ExpiresAt <= now)
        {
            // An environment that expired and was stopped would be stopped again at once: it gets the default life from now.
            environment.ExpiresAt = Workdays.Add(now, (await _configuration.GetExpiryAsync(cancellationToken).ConfigureAwait(false)).Default);
        }

        environment.UpdatedAt = now;
        EnvironmentsEvents.Publish(_outbox, EnvironmentsEvents.EnvironmentStarted, environment);
        await _unit.CommitAsync(cancellationToken).ConfigureAwait(false);
        return deployment;
    }

    /// <summary>
    /// Extends the life of a running environment (PRD E5): the workdays are added to its expiry, or to now when it has passed, and the total from now never goes beyond the longest life. A stopped environment
    /// has no expiry to extend; starting it gives it a new one.
    /// </summary>
    public async Task ExtendAsync(Environment environment, ExtendEnvironment request, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(environment);
        ArgumentNullException.ThrowIfNull(request);
        new ExtendEnvironmentValidator().Validate(request).ThrowIfInvalid();
        await RequireChangeAsync(environment, cancellationToken).ConfigureAwait(false);
        if (environment.WantedState != WantedStates.Running)
        {
            throw EolentException.Of(environment.WantedState == WantedStates.Stopped ? "Environments.Environments.Stopped" : "Environments.Environments.Destroyed", 409);
        }

        if (environment.IsKept)
        {
            throw EolentException.Of("Environments.Environments.Kept", 409); // nothing to extend: it has no expiry
        }

        var now = _time.GetUtcNow();
        var max = (await _configuration.GetExpiryAsync(cancellationToken).ConfigureAwait(false)).Max;
        var extended = Workdays.Add(environment.ExpiresAt > now ? environment.ExpiresAt : now, request.Workdays);
        if (extended > Workdays.Add(now, max)) // the moment itself, not whole workdays: the total from now is never more than the longest life
        {
            throw EolentException.Of("Environments.Environments.ExpiryTooFar", 422, ("max", max), ("left", Workdays.Between(now, environment.ExpiresAt)));
        }

        environment.ExpiresAt = extended;
        EnvironmentsEvents.Publish(_outbox, EnvironmentsEvents.EnvironmentExtended, environment);
        environment.UpdatedAt = now;
        await _unit.CommitAsync(cancellationToken).ConfigureAwait(false);
    }

    /// <summary>
    /// Keeps an environment without an expiry (PRD E9): the worker no longer stops it for its age, nor destroys it after a stop. A running or a stopped environment can be kept; keeping one again replaces the
    /// reason. Whoever holds the permission can keep anyone's environment. It still takes its place of the running limit, and a person can still stop or destroy it.
    /// </summary>
    public async Task KeepAsync(Environment environment, KeepEnvironment request, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(environment);
        ArgumentNullException.ThrowIfNull(request);
        new KeepEnvironmentValidator().Validate(request).ThrowIfInvalid();
        var caller = await RequireKeepAsync(cancellationToken).ConfigureAwait(false);
        if (environment.WantedState == WantedStates.Destroyed)
        {
            throw EolentException.Of("Environments.Environments.Destroyed", 409);
        }

        MarkKept(environment, caller, request.Reason, _time.GetUtcNow());
        await _unit.CommitAsync(cancellationToken).ConfigureAwait(false);
    }

    /// <summary>
    /// Stops keeping an environment (PRD E9): it expires again, with the default life from now, and the grace period of a stopped one starts now, so it is never stopped or destroyed at once. Releasing an
    /// environment that is not kept changes nothing.
    /// </summary>
    public async Task ReleaseAsync(Environment environment, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(environment);
        await RequireKeepAsync(cancellationToken).ConfigureAwait(false);
        if (environment.WantedState == WantedStates.Destroyed)
        {
            throw EolentException.Of("Environments.Environments.Destroyed", 409);
        }

        if (!environment.IsKept)
        {
            return;
        }

        var now = _time.GetUtcNow();
        environment.KeptAt = null;
        environment.KeptBy = null;
        environment.KeptReason = null;
        environment.ReleasedAt = now;
        environment.ExpiresAt = Workdays.Add(now, (await _configuration.GetExpiryAsync(cancellationToken).ConfigureAwait(false)).Default);
        environment.UpdatedAt = now;
        EnvironmentsEvents.Publish(_outbox, EnvironmentsEvents.EnvironmentReleased, environment);
        await _unit.CommitAsync(cancellationToken).ConfigureAwait(false);
    }

    private void MarkKept(Environment environment, Caller caller, string reason, DateTimeOffset now)
    {
        environment.KeptAt ??= now; // keeping again replaces the reason and the keeper, not the moment it was first kept
        environment.KeptBy = caller.Id.ToString();
        environment.KeptReason = reason.Trim();
        environment.UpdatedAt = now;
        EnvironmentsEvents.Publish(_outbox, EnvironmentsEvents.EnvironmentKept, environment);
    }

    // PRD E9: checked here as well as at the endpoint, because creating a kept environment comes through another operation.
    private async Task<Caller> RequireKeepAsync(CancellationToken cancellationToken)
    {
        var caller = RequireCaller();
        return await _permissions.HasAsync(caller, Keep, cancellationToken).ConfigureAwait(false) ? caller : throw EolentException.Forbidden();
    }

    /// <summary>
    /// Asks for an environment to be destroyed (PRD E6): it is wanted destroyed at once, a waiting deployment is cancelled, and the worker removes its containers, stack and clones; the name and the host name are
    /// freed only when that has finished. Destroying again changes nothing.
    /// </summary>
    public async Task DestroyAsync(Environment environment, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(environment);
        await RequireChangeAsync(environment, cancellationToken).ConfigureAwait(false);
        if (environment.WantedState == WantedStates.Destroyed)
        {
            return;
        }

        var now = _time.GetUtcNow();
        environment.WantedState = WantedStates.Destroyed;
        environment.UpdatedAt = now;
        foreach (var waiting in (await _store.DeploymentsAsync(environment.Id, cancellationToken).ConfigureAwait(false)).Where(static d => d.State == DeploymentStates.Queued))
        {
            waiting.State = DeploymentStates.Cancelled;
            waiting.WaitingFor = null;
            waiting.FinishedAt = now;
            waiting.UpdatedAt = now;
        }

        await _unit.CommitAsync(cancellationToken).ConfigureAwait(false);
    }

    /// <summary>
    /// The preview of PRD D9: the rendering an environment would get if it were deployed now (its slots resolved anew as a redeploy would, the settings as they are), with every secret as a placeholder, so
    /// it can be read by whoever holds the permission. It changes nothing: no deployment, no database, no clone, no write.
    /// </summary>
    public Task<EnvironmentPreview> PreviewAsync(Environment environment, CancellationToken cancellationToken) => PreviewAsync(environment, null, cancellationToken);

    /// <summary>
    /// The preview with other refs (PRD D9, L5): as <see cref="PreviewAsync(Environment, CancellationToken)"/>, but the components named in <paramref name="components"/> take the ref asked for (a branch, or a pull request that follows or is pinned),
    /// exactly as a redeploy would resolve them, so a person sees the rendering before deploying it. Nothing is stored. Naming refs needs the right to change the environment (as a redeploy does): it asks the code host about branches and pull requests.
    /// </summary>
    public async Task<EnvironmentPreview> PreviewAsync(Environment environment, IReadOnlyList<ComponentChoice>? components, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(environment);
        new RedeployEnvironmentValidator().Validate(new RedeployEnvironment(components)).ThrowIfInvalid();
        if (components is { Count: > 0 })
        {
            // Naming refs asks the code host about branches and pull requests just as a redeploy does, so it needs the right to change the environment; the preview of now needs only the right to read previews.
            await RequireChangeAsync(environment, cancellationToken).ConfigureAwait(false);
        }
        if (environment.WantedState == WantedStates.Destroyed)
        {
            throw EolentException.Of("Environments.Environments.Destroyed", 409);
        }

        var definition = DefinitionOf(environment);
        var deployments = await _store.DeploymentsAsync(environment.Id, cancellationToken).ConfigureAwait(false);
        var slots = await ResolveAsync(definition, components ?? [], deployments.Count > 0 ? SlotsOf(deployments[0]) : [], cancellationToken).ConfigureAwait(false);
        var proxy = await _configuration.GetProxyAsync(cancellationToken).ConfigureAwait(false);
        var cloneRoot = (await _configuration.GetCloneRootAsync(cancellationToken).ConfigureAwait(false)).TrimEnd('/');
        var directories = slots.ToDictionary(static s => s.Component, s => cloneRoot + "/" + CloneName(environment, s.Component), StringComparer.Ordinal);
        var names = environment.ProtectedSecret is null ? [] : _secrets.Reveal(environment.Id, environment.ProtectedSecret)?.Keys.ToList() ?? [];
        var placeholders = names.ToDictionary(static n => n, static n => GeneratedSecrets.Placeholder(n), StringComparer.Ordinal);
        DatabaseInput? database = null;
        if (environment.DatabaseName is { } databaseName && environment.DatabaseLogin is { } databaseLogin)
        {
            var settings = await _configuration.GetDatabaseAsync(cancellationToken).ConfigureAwait(false)
                ?? throw EolentException.Of("Environments.Database.NotConfigured", 422);
            database = new DatabaseInput(settings.Server, settings.Network, databaseName, databaseLogin);
        }

        try
        {
            var compose = ComposeRenderer.Render(new RenderInput(environment.EngineStackName, environment.HostName, definition, directories, cloneRoot, placeholders, proxy, database));
            return new EnvironmentPreview(compose, Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(compose))), slots);
        }
        catch (RenderException failure)
        {
            throw EolentException.Of("Environments.Environments.PreviewFailed", 422, ("reason", failure.Code), ("detail", failure.Message));
        }
    }

    /// <summary>
    /// Follows the pull requests of a running environment (PRD L4, L5): a slot that follows a pull request whose head moved gets a new deployment with the new commit (reason <c>follow</c>, requested by the
    /// system, never waiting for capacity: the environment holds its place). A pull request that is merged, declined or gone stops being followed; nothing is undeployed and the environment shows a notice.
    /// An environment that is not running, or that has a deployment queued or building, is left alone (a start resolves the refs anew). Returns whether a deployment was queued. Saves what it changed.
    /// </summary>
    public async Task<bool> FollowAsync(Environment environment, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(environment);
        if (environment.WantedState != WantedStates.Running)
        {
            return false;
        }

        var deployments = await _store.DeploymentsAsync(environment.Id, cancellationToken).ConfigureAwait(false);
        if (deployments.Any(static d => d.State is DeploymentStates.Queued or DeploymentStates.Building))
        {
            return false;
        }

        var last = deployments.FirstOrDefault(static d => d.State != DeploymentStates.Cancelled);
        if (last is null)
        {
            return false;
        }

        var next = new List<DeploymentSlot>();
        var notices = new List<string>();
        var moved = false;
        foreach (var slot in SlotsOf(last))
        {
            if (slot.PullRequestId is not { } id || slot.Pinned)
            {
                next.Add(slot);
                continue;
            }

            var pullRequest = await _pullRequests.GetAsync(id, cancellationToken).ConfigureAwait(false);
            if (pullRequest is null || pullRequest.State != "open")
            {
                notices.Add(slot.Component + ": " + (pullRequest?.State ?? "gone"));
                next.Add(slot);
            }
            else if (pullRequest.HeadCommit != slot.Commit)
            {
                next.Add(slot with { Commit = pullRequest.HeadCommit, Branch = pullRequest.SourceBranch, PullRequestTitle = pullRequest.Title });
                moved = true;
            }
            else
            {
                next.Add(slot);
            }
        }

        var now = _time.GetUtcNow();
        var joined = string.Join("; ", notices);
        var notice = notices.Count == 0 ? null : joined.Length <= EnvironmentLimits.FollowNotice ? joined : string.Concat(joined.AsSpan(0, EnvironmentLimits.FollowNotice - 1), "…"); // the column is as long as the limit: many components must not fail the save
        var changed = environment.FollowNotice != notice;
        environment.FollowNotice = notice;
        if (moved)
        {
            _store.Add(NewDeployment(environment, deployments.Max(static d => d.Sequence) + 1, DeploymentReasons.Follow, null, next, now));
        }

        if (changed || moved)
        {
            environment.UpdatedAt = now;
            await _unit.CommitAsync(cancellationToken).ConfigureAwait(false);
        }

        return moved;
    }

    /// <summary>The moment, the grace period and the queue that what is shown with an environment is computed from (PRD E5, D7).</summary>
    public async Task<EnvironmentClock> ClockAsync(CancellationToken cancellationToken)
        => new(_time.GetUtcNow(), (await _configuration.GetExpiryAsync(cancellationToken).ConfigureAwait(false)).Grace, await QueuePositionsAsync(cancellationToken).ConfigureAwait(false));

    /// <summary>One environment; <see cref="EolentException.NotFound"/> when there is none.</summary>
    public async Task<Environment> GetRequiredAsync(Guid id, CancellationToken cancellationToken)
        => await _store.GetAsync(id, cancellationToken).ConfigureAwait(false) ?? throw EolentException.NotFound();

    /// <summary>The position of each environment that waits for capacity, 1 for the one that is next (PRD D7). An environment that does not wait is not in it.</summary>
    public async Task<IReadOnlyDictionary<Guid, int>> QueuePositionsAsync(CancellationToken cancellationToken)
    {
        var queue = Places.Queue(await _store.UnfinishedAsync(cancellationToken).ConfigureAwait(false));
        return queue.Select(static (d, i) => (d.EnvironmentId, Position: i + 1)).ToDictionary(static p => p.EnvironmentId, static p => p.Position);
    }

    /// <summary>The deployments of an environment, newest first.</summary>
    public Task<IReadOnlyList<Deployment>> DeploymentsAsync(Guid environmentId, CancellationToken cancellationToken) => _store.DeploymentsAsync(environmentId, cancellationToken);

    /// <summary>The tenant's engine report, or null before the first run (PRD M1).</summary>
    public Task<EngineReport?> EngineReportAsync(CancellationToken cancellationToken) => _store.EngineReportAsync(cancellationToken);

    /// <summary>One deployment of an environment, or null.</summary>
    public Task<Deployment?> DeploymentAsync(Guid environmentId, Guid deploymentId, CancellationToken cancellationToken) => _store.DeploymentAsync(environmentId, deploymentId, cancellationToken);

    /// <summary>A page of environments, newest first.</summary>
    public Task<EnvironmentPage> ListAsync(int limit, EnvironmentPosition? after, bool includeDestroyed, CancellationToken cancellationToken)
        => _store.ListAsync(limit, after, includeDestroyed, cancellationToken);

    /// <summary>The addresses of the exposed components (PRD E7), or none when the root domain is not set.</summary>
    public async Task<IReadOnlyList<(string Component, string Url)>> LinksAsync(Environment environment, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(environment);
        var proxy = await _configuration.GetProxyAsync(cancellationToken).ConfigureAwait(false);
        return proxy.RootDomain.Length == 0
            ? []
            : [.. DefinitionOf(environment).Components.Where(static c => c.IsExposed).Select(c => (c.Name, ComposeRenderer.Url(c.Name, environment.HostName, proxy.RootDomain)))];
    }

    /// <inheritdoc />
    public async Task<EnvironmentInfo?> GetAsync(Guid id, CancellationToken cancellationToken)
    {
        var found = await _store.GetManyAsync([id], cancellationToken).ConfigureAwait(false);
        return found.Count == 0 ? null : Info(found[0]);
    }

    /// <inheritdoc />
    public async Task<IReadOnlyList<EnvironmentInfo>> GetManyAsync(IReadOnlyCollection<Guid> ids, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(ids);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(ids.Count, IEnvironmentLookup.MaxItems);
        return [.. (await _store.GetManyAsync(ids, cancellationToken).ConfigureAwait(false)).Select(Info)];
    }

    /// <inheritdoc />
    public async Task<IReadOnlyList<EnvironmentInfo>> SearchAsync(string text, int limit, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(text);
        ArgumentOutOfRangeException.ThrowIfLessThan(limit, 1);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(limit, IEnvironmentLookup.MaxItems);
        return [.. (await _store.SearchAsync(text, limit, cancellationToken).ConfigureAwait(false)).Select(Info)];
    }

    private static EnvironmentInfo Info(Environment e) => new(e.Id, e.Name);

    private static string Digest(string text) => Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(text)));

    private Deployment NewDeployment(Environment environment, int sequence, string reason, string? requestedBy, IReadOnlyList<DeploymentSlot> slots, DateTimeOffset now) => new()
    {
        Id = _ids.NewId(),
        EnvironmentId = environment.Id,
        Sequence = sequence,
        Reason = reason,
        RequestedBySubject = requestedBy,
        State = DeploymentStates.Queued,
        RequestedAt = now,
        SlotsJson = JsonSerializer.Serialize(slots, Json),
        CreatedAt = now,
        UpdatedAt = now,
    };

    private Caller RequireCaller() => _caller.Current ?? throw EolentException.Unauthenticated();

    // PRD E3: the owner may change their own; anyone else needs the "any" permission.
    private async Task<Caller> RequireChangeAsync(Environment environment, CancellationToken cancellationToken)
    {
        var caller = RequireCaller();
        if (environment.OwnerSubject != caller.Id.ToString() && !await _permissions.HasAsync(caller, ChangeAny, cancellationToken).ConfigureAwait(false))
        {
            throw EolentException.Forbidden();
        }

        return caller;
    }

    // PRD E2: the requested name if it is free, else the first free one in pool order.
    private async Task<string> ChooseHostNameAsync(Guid templateId, string? requested, IReadOnlyList<Environment> living, CancellationToken cancellationToken)
    {
        var pool = await _templates.GetHostNamesAsync(templateId, cancellationToken).ConfigureAwait(false) ?? [];
        var held = living.ToDictionary(static e => e.HostName, static e => e.Name, StringComparer.Ordinal);
        if (!string.IsNullOrWhiteSpace(requested))
        {
            var wanted = requested.Trim().ToLowerInvariant();
            if (!pool.Contains(wanted, StringComparer.Ordinal))
            {
                throw new EolentValidationException([ValidationItem.Invalid("/hostName")]);
            }

            if (!held.ContainsKey(wanted))
            {
                return wanted;
            }
        }

        return pool.FirstOrDefault(h => !held.ContainsKey(h))
            ?? throw EolentException.Of("Environments.Environments.NoHostName", 409, ("holders", string.Join(", ", pool.Where(held.ContainsKey).Select(h => held[h]))));
    }

    // PRD L1 to L3: every built component gets a slot, resolved through sources to a commit now.
    private async Task<IReadOnlyList<DeploymentSlot>> ResolveAsync(VersionDefinition definition, IReadOnlyList<ComponentChoice> choices, IReadOnlyList<DeploymentSlot> previous, CancellationToken cancellationToken)
    {
        var built = definition.Components.Where(static c => c.Kind == "build").ToList();
        for (var i = 0; i < choices.Count; i++)
        {
            if (!built.Any(c => c.Name == choices[i].Component) || choices.Take(i).Any(c => c.Component == choices[i].Component))
            {
                throw new EolentValidationException([ValidationItem.Invalid($"/components/{i}/component")]);
            }
        }

        var slots = new List<DeploymentSlot>();
        foreach (var component in built)
        {
            if (component.ProjectId is not { } projectId)
            {
                throw EolentException.Of("Environments.Environments.RepositoryInactive", 422, ("component", component.Name));
            }

            var project = await _projects.GetAsync(projectId, cancellationToken).ConfigureAwait(false);
            if (project is null || project.State != "active")
            {
                throw EolentException.Of("Environments.Environments.RepositoryInactive", 422, ("component", component.Name));
            }

            // A component that is not listed keeps the ref of the last deployment (a redeploy), else runs the default branch.
            var choice = choices.FirstOrDefault(c => c.Component == component.Name);
            var before = previous.FirstOrDefault(s => s.Component == component.Name);
            var pullRequestId = choice is not null ? choice.PullRequestId : before?.PullRequestId;
            if (choice is null && before?.PullRequestId is { } inherited)
            {
                // A pull request slot the request does not name keeps what it had when the slot is pinned (the commit is the pin) or when its pull request is not open any more (PRD L4: nothing is undeployed, so
                // a start or a redeploy does not fail on it); only a choice made now is refused for a pull request that is not open.
                var current = await _pullRequests.GetAsync(inherited, cancellationToken).ConfigureAwait(false);
                if (before.Pinned || current is null || current.State != "open")
                {
                    slots.Add(before);
                    continue;
                }
            }

            if (pullRequestId is { } id)
            {
                var pinned = choice is not null ? choice.Pinned ?? (before?.PullRequestId == id && before.Pinned) : before?.Pinned ?? false;
                slots.Add((await PullRequestSlotAsync(component.Name, project, id, cancellationToken).ConfigureAwait(false)) with { Pinned = pinned });
                continue;
            }

            var named = choice is not null ? choice.Branch?.Trim() : before?.RefKind == RefKinds.Branch ? before.Branch : null;
            var (kind, branch) = !string.IsNullOrEmpty(named)
                ? (RefKinds.Branch, named)
                : (RefKinds.DefaultBranch, project.DefaultBranch ?? throw EolentException.Of("Environments.Environments.NoDefaultBranch", 422, ("component", component.Name)));
            var head = await _branches.GetHeadAsync(projectId, branch, cancellationToken).ConfigureAwait(false);
            var commit = head.Outcome switch
            {
                BranchLookupOutcome.Found => head.Commit!,
                BranchLookupOutcome.BranchNotFound => throw EolentException.Of("Environments.Environments.BranchNotFound", 422, ("component", component.Name), ("branch", branch)),
                BranchLookupOutcome.ProjectNotFound => throw EolentException.Of("Environments.Environments.RepositoryInactive", 422, ("component", component.Name)),
                _ => throw EolentException.Of("Environments.Environments.CodeHostFailed", 502, ("component", component.Name), ("reason", head.FailureCode ?? "failed")),
            };
            slots.Add(new DeploymentSlot(component.Name, kind, projectId, project.HostKey + "/" + project.RepoKey, project.CloneUrl, branch, commit));
        }

        return slots;
    }

    private async Task<DeploymentSlot> PullRequestSlotAsync(string component, ProjectInfo project, Guid pullRequestId, CancellationToken cancellationToken)
    {
        var pullRequest = await _pullRequests.GetAsync(pullRequestId, cancellationToken).ConfigureAwait(false);
        if (pullRequest is null || pullRequest.ProjectId != project.Id)
        {
            throw EolentException.Of("Environments.Environments.PullRequestOtherRepository", 422, ("component", component));
        }

        if (pullRequest.State != "open")
        {
            throw EolentException.Of("Environments.Environments.PullRequestNotOpen", 422, ("component", component), ("number", pullRequest.Number));
        }

        if (pullRequest.IsFromFork)
        {
            throw EolentException.Of("Environments.Environments.PullRequestFromFork", 422, ("component", component), ("number", pullRequest.Number));
        }

        return new DeploymentSlot(component, RefKinds.PullRequest, project.Id, project.HostKey + "/" + project.RepoKey, project.CloneUrl, pullRequest.SourceBranch, pullRequest.HeadCommit, pullRequest.Id, pullRequest.Number, pullRequest.Title);
    }
}
