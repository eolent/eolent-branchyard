using System;
using System.Collections.Generic;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using Branchyard.Environments.Application.Database;
using Branchyard.Environments.Application.Engine;
using Branchyard.Environments.Application.Rendering;
using Branchyard.Environments.Domain;
using Eolent.Kernel.Jobs;
using Eolent.Kernel.Outbox;
using Eolent.Kernel.Persistence;
using Environment = Branchyard.Environments.Domain.Environment;

namespace Branchyard.Environments.Application;

/// <summary>What one run of the worker did.</summary>
/// <param name="Destroyed">Environments whose removal finished.</param>
/// <param name="Deployed">Deployments that succeeded.</param>
/// <param name="Failed">Deployments that failed.</param>
/// <param name="Observed">Environments whose state was read from the engine.</param>
/// <param name="Stopped">Environments whose containers were stopped (PRD E4, E6).</param>
public sealed record WorkResult(int Destroyed, int Deployed, int Failed, int Observed, int Stopped = 0);

/// <summary>
/// The worker of the module: the only code that talks to the engine. One run (the job <c>Environments.Work</c>, every minute) does, in order: the removals that were asked for
/// (PRD E6), the waiting deployments one by one, oldest first (PRD D1, D8 with one build at a time), and the observed state of the living environments (PRD E4). Every step commits on its own, so what is
/// done stays done when a later step fails, and a run that is cut short leaves work the next one finishes.
/// </summary>
public sealed class EnvironmentWorker
{
    private readonly IEnvironmentStore _store;
    private readonly IUnitOfWork _unit;
    private readonly TimeProvider _time;
    private readonly IEnvironmentEngine _engine;
    private readonly IEnvironmentsConfiguration _configuration;
    private readonly IEnvironmentSecrets _secrets;
    private readonly IEnvironmentDatabase _database;
    private readonly IOutbox _outbox;
    private readonly EnvironmentService _service;

    /// <summary>Creates the worker.</summary>
    public EnvironmentWorker(IEnvironmentStore store, IUnitOfWork unit, TimeProvider time, IEnvironmentEngine engine, IEnvironmentsConfiguration configuration, IEnvironmentSecrets secrets, IEnvironmentDatabase database, IOutbox outbox, EnvironmentService service)
    {
        _service = service ?? throw new ArgumentNullException(nameof(service));
        _outbox = outbox ?? throw new ArgumentNullException(nameof(outbox));
        _database = database ?? throw new ArgumentNullException(nameof(database));
        _store = store ?? throw new ArgumentNullException(nameof(store));
        _unit = unit ?? throw new ArgumentNullException(nameof(unit));
        _time = time ?? throw new ArgumentNullException(nameof(time));
        _engine = engine ?? throw new ArgumentNullException(nameof(engine));
        _configuration = configuration ?? throw new ArgumentNullException(nameof(configuration));
        _secrets = secrets ?? throw new ArgumentNullException(nameof(secrets));
    }

    /// <summary>Runs once.</summary>
    public async Task<WorkResult> RunAsync(CancellationToken cancellationToken)
    {
        var living = await _store.LivingAsync(cancellationToken).ConfigureAwait(false);
        var byId = living.ToDictionary(static e => e.Id);
        var unfinished = await _store.UnfinishedAsync(cancellationToken).ConfigureAwait(false);

        // A deployment still building when a run starts was cut off (the job runs one at a time): it failed, and the next request starts again.
        foreach (var stale in unfinished.Where(static d => d.State == DeploymentStates.Building))
        {
            Finish(stale, DeploymentStates.Failed, "Environments.Deploy.Interrupted", "The worker stopped while this deployment ran (the application restarted or the job timed out). Deploy again.");
            if (byId.TryGetValue(stale.EnvironmentId, out var interrupted))
            {
                EnvironmentsEvents.Publish(_outbox, EnvironmentsEvents.DeploymentFailed, interrupted, stale);
            }
        }

        await _unit.CommitAsync(cancellationToken).ConfigureAwait(false);

        var expiry = await _configuration.GetExpiryAsync(cancellationToken).ConfigureAwait(false);
        await ExpireAsync(living, expiry, cancellationToken).ConfigureAwait(false);

        // PRD L4: a followed pull request that moved is a new deployment, built in this same run.
        var followed = false;
        foreach (var environment in living.Where(static e => e.WantedState == WantedStates.Running))
        {
            followed |= await _service.FollowAsync(environment, cancellationToken).ConfigureAwait(false);
        }

        if (followed)
        {
            unfinished = await _store.UnfinishedAsync(cancellationToken).ConfigureAwait(false);
        }

        var destroyed = 0;
        foreach (var environment in living.Where(static e => e.WantedState == WantedStates.Destroyed))
        {
            destroyed += await DestroyAsync(environment, cancellationToken).ConfigureAwait(false) ? 1 : 0;
        }

        var stopped = 0;
        foreach (var environment in living.Where(static e => e.WantedState == WantedStates.Stopped))
        {
            stopped += await StopAsync(environment, cancellationToken).ConfigureAwait(false);
        }

        await GrantPlacesAsync(living, unfinished, cancellationToken).ConfigureAwait(false);

        var (deployed, failed) = (0, 0);
        foreach (var deployment in unfinished.Where(static d => d.State == DeploymentStates.Queued && d.WaitingFor is null))
        {
            if (!byId.TryGetValue(deployment.EnvironmentId, out var environment) || environment.WantedState != WantedStates.Running)
            {
                Finish(deployment, DeploymentStates.Cancelled, null, null);
                await _unit.CommitAsync(cancellationToken).ConfigureAwait(false);
                continue;
            }

            if (await DeployAsync(environment, deployment, cancellationToken).ConfigureAwait(false))
            {
                deployed++;
            }
            else
            {
                failed++;
            }
        }

        var observed = await ObserveAsync(living, cancellationToken).ConfigureAwait(false);
        return new WorkResult(destroyed, deployed, failed, observed, stopped);
    }

    // PRD D7, X2: the only place where a place is granted. The requests of a create or a start wait for capacity, oldest first; as many are let through as there are free places, after the stops of this run
    // have been confirmed. The job runs one at a time, so two requests cannot both take the last place; a request of an environment that is no longer wanted running is cancelled.
    private async Task GrantPlacesAsync(IReadOnlyList<Environment> living, IReadOnlyList<Deployment> unfinished, CancellationToken cancellationToken)
    {
        var queue = Places.Queue(unfinished);
        if (queue.Count == 0)
        {
            return;
        }

        var maxRunning = await _configuration.GetMaxRunningAsync(cancellationToken).ConfigureAwait(false);
        var holders = Places.Holders(living, queue.Select(static d => d.EnvironmentId).ToHashSet());
        var free = maxRunning - holders.Count;
        var holding = holders.Select(static e => e.Id).ToHashSet();
        var byId = living.ToDictionary(static e => e.Id);
        foreach (var waiting in queue)
        {
            if (!byId.TryGetValue(waiting.EnvironmentId, out var environment) || environment.WantedState != WantedStates.Running)
            {
                Finish(waiting, DeploymentStates.Cancelled, null, null);
            }
            else if (holding.Contains(environment.Id))
            {
                // Its containers still run (a stop was asked for and taken back by a start): it already holds its place, so the grant takes none.
                waiting.WaitingFor = null;
                waiting.UpdatedAt = _time.GetUtcNow();
            }
            else if (free > 0)
            {
                waiting.WaitingFor = null;
                waiting.UpdatedAt = _time.GetUtcNow();
                free--;
            }
        }

        await _unit.CommitAsync(cancellationToken).ConfigureAwait(false);
    }

    // PRD E5: a running environment past its expiry is stopped, and a stopped one that has stayed for the grace period (from its last stop) is destroyed; both are only wishes here, carried out by the steps
    // below in this same run. A stop for expiry is the stop of E6: data, database and host name stay.
    private async Task ExpireAsync(IReadOnlyList<Environment> living, ExpirySettings expiry, CancellationToken cancellationToken)
    {
        var now = _time.GetUtcNow();
        foreach (var environment in living)
        {
            if (environment.IsKept)
            {
                continue; // PRD E9: no expiry, no notice of one, and no destroy after a stop
            }

            if (environment.WantedState == WantedStates.Running && environment.ExpiresAt <= now)
            {
                environment.WantedState = WantedStates.Stopped;
                environment.StoppedAt = now;
                foreach (var waiting in (await _store.DeploymentsAsync(environment.Id, cancellationToken).ConfigureAwait(false)).Where(static d => d.State == DeploymentStates.Queued))
                {
                    Finish(waiting, DeploymentStates.Cancelled, null, null);
                }
            }
            else if (environment.DestroyAtOf(expiry.Grace) is { } destroyAt && destroyAt <= now)
            {
                environment.WantedState = WantedStates.Destroyed;
            }
            else if (environment.WantedState == WantedStates.Running && environment.ExpiringNoticeFor != environment.ExpiresAt && Workdays.Add(now, 1) >= environment.ExpiresAt)
            {
                // PRD section 7: one notice per expiry (an extension moves ExpiresAt, so the next expiry gets its own).
                environment.ExpiringNoticeFor = environment.ExpiresAt;
                EnvironmentsEvents.Publish(_outbox, EnvironmentsEvents.EnvironmentExpiring, environment);
            }
            else
            {
                continue;
            }

            environment.UpdatedAt = now;
        }

        await _unit.CommitAsync(cancellationToken).ConfigureAwait(false);
    }

    // PRD E4, E6: what is wanted stopped must not run. The engine's state is read every run; containers that run (after a server restart, or a stop that was asked for) are stopped, and the stop is
    // confirmed (observed state stopped) only when the engine has stopped them: a place of the running limit is held until then (ERD section 5). A stack that is not there stops as a no-op, and a state the engine does not know is stopped too, never taken for stopped.
    private async Task<int> StopAsync(Environment environment, CancellationToken cancellationToken)
    {
        var stopped = 0;
        var changed = false;
        try
        {
            var oneTime = EnvironmentService.DefinitionOf(environment).Components.Where(static c => c.IsOneTime).Select(static c => c.Name).ToList();
            var state = await _engine.GetStateAsync(environment.EngineStackName, oneTime, cancellationToken).ConfigureAwait(false);
            // "Unknown" is not "stopped": the engine answers it for a stack that is not there and for a state it does not know, and only the engine's stop tells them apart (a stack that is not there is not an error).
            if (state is not (ObservedStates.Stopped or ObservedStates.Destroyed))
            {
                await _engine.StopAsync(environment.EngineStackName, cancellationToken).ConfigureAwait(false);
                stopped = 1;
            }

            // An environment that is stopped and observed stopped is left alone: nothing is written on every run for the idle ones.
            if (stopped == 1 || environment.ObservedState != ObservedStates.Stopped || environment.ObservationNote is not null)
            {
                var wasStopped = environment.ObservedState == ObservedStates.Stopped;
                environment.ObservedState = ObservedStates.Stopped;
                environment.ObservedAt = _time.GetUtcNow();
                environment.ObservationNote = null;
                changed = true;
                if (!wasStopped)
                {
                    EnvironmentsEvents.Publish(_outbox, EnvironmentsEvents.EnvironmentStopped, environment);
                }
            }
        }
        catch (EngineException failure)
        {
            var note = GeneratedSecrets.Redact("Stop: " + failure.Message, Secrets(environment), EnvironmentLimits.ObservationNote);
            if (environment.ObservationNote != note)
            {
                environment.ObservationNote = note;
                changed = true;
            }
        }

        if (changed)
        {
            environment.UpdatedAt = _time.GetUtcNow();
            await _unit.CommitAsync(cancellationToken).ConfigureAwait(false);
        }

        return stopped;
    }

    private async Task<bool> DestroyAsync(Environment environment, CancellationToken cancellationToken)
    {
        var secrets = Secrets(environment);
        try
        {
            var clones = EnvironmentService.DefinitionOf(environment).Components.Where(static c => c.Kind == "build").Select(c => EnvironmentService.CloneName(environment, c.Name)).ToList();
            await _engine.DestroyAsync(environment.EngineStackName, clones, cancellationToken).ConfigureAwait(false);
        }
        catch (EngineException failure)
        {
            environment.ObservationNote = GeneratedSecrets.Redact("Destroy: " + failure.Message, secrets, EnvironmentLimits.ObservationNote);
            environment.UpdatedAt = _time.GetUtcNow();
            await _unit.CommitAsync(cancellationToken).ConfigureAwait(false);
            return false;
        }

        if (environment.DatabaseName is { } databaseName && environment.DatabaseLogin is { } databaseLogin)
        {
            // PRD D6: the database and the login go with the environment; the removal is not finished until they are gone, and the next run tries again.
            try
            {
                await _database.DropAsync(databaseName, databaseLogin, cancellationToken).ConfigureAwait(false);
            }
            catch (DatabaseAdminException failure)
            {
                // With the settings gone the destroy cannot finish: say so, so the operator looks at the settings and not at the engine.
                var text = failure.Code == "Environments.Database.NotConfigured"
                    ? "the database of this environment cannot be dropped because the database settings are missing or incomplete (keep them set while any environment has a database): " + failure.Message
                    : failure.Message;
                environment.ObservationNote = GeneratedSecrets.Redact("Destroy: " + text, secrets, EnvironmentLimits.ObservationNote);
                environment.UpdatedAt = _time.GetUtcNow();
                await _unit.CommitAsync(cancellationToken).ConfigureAwait(false);
                return false;
            }
        }

        var now = _time.GetUtcNow();
        environment.DestroyedAt = now;
        environment.ObservedState = ObservedStates.Destroyed;
        environment.ObservedAt = now;
        environment.ObservationNote = null;
        environment.ProtectedSecret = null; // ERD section 7: the values go with the environment.
        environment.UpdatedAt = now;
        EnvironmentsEvents.Publish(_outbox, EnvironmentsEvents.EnvironmentDestroyed, environment);
        await _unit.CommitAsync(cancellationToken).ConfigureAwait(false);
        return true;
    }

    private async Task<bool> DeployAsync(Environment environment, Deployment deployment, CancellationToken cancellationToken)
    {
        var now = _time.GetUtcNow();
        deployment.State = DeploymentStates.Building;
        deployment.StartedAt = now;
        deployment.UpdatedAt = now;
        environment.ObservedState = ObservedStates.Creating;
        environment.UpdatedAt = now;
        EnvironmentsEvents.Publish(_outbox, EnvironmentsEvents.DeploymentStarted, environment, deployment);
        await _unit.CommitAsync(cancellationToken).ConfigureAwait(false);

        var secrets = Secrets(environment);
        string compose;
        EngineDeployment request;
        try
        {
            var definition = EnvironmentService.DefinitionOf(environment);
            var slots = EnvironmentService.SlotsOf(deployment);
            var proxy = await _configuration.GetProxyAsync(cancellationToken).ConfigureAwait(false);
            var database = await EnsureDatabaseAsync(environment, secrets, cancellationToken).ConfigureAwait(false);
            var cloneRoot = (await _configuration.GetCloneRootAsync(cancellationToken).ConfigureAwait(false)).TrimEnd('/');
            var clones = slots.Select(s => new EngineClone(EnvironmentService.CloneName(environment, s.Component), s.CloneUrl, s.Branch, s.Commit, cloneRoot + "/" + EnvironmentService.CloneName(environment, s.Component))).ToList();
            var directories = slots.Zip(clones).ToDictionary(static p => p.First.Component, static p => p.Second.Directory, StringComparer.Ordinal);
            var input = new RenderInput(environment.EngineStackName, environment.HostName, definition, directories, cloneRoot, secrets, proxy, database);

            // The engine gets the real values; the record keeps the same rendering with placeholders (PRD D5).
            compose = ComposeRenderer.Render(input);
            deployment.ComposeText = ComposeRenderer.Render(input with { Secrets = secrets.ToDictionary(static s => s.Key, static s => GeneratedSecrets.Placeholder(s.Key), StringComparer.Ordinal) });
            deployment.ComposeDigest = Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(deployment.ComposeText)));
            request = new EngineDeployment(environment.EngineStackName, compose, clones, definition.Components.Where(static c => c.IsOneTime).Select(static c => c.Name).ToList());
        }
        catch (RenderException failure)
        {
            return await FailAsync(environment, deployment, failure.Code, failure.Message, secrets, cancellationToken).ConfigureAwait(false);
        }
        catch (DatabaseAdminException failure)
        {
            return await FailAsync(environment, deployment, failure.Code, failure.Message, secrets, cancellationToken).ConfigureAwait(false);
        }

        EngineOutcome outcome;
        try
        {
            outcome = await _engine.DeployAsync(request, cancellationToken).ConfigureAwait(false);
        }
        catch (EngineException failure)
        {
            return await FailAsync(environment, deployment, failure.Code, failure.Message, secrets, cancellationToken).ConfigureAwait(false);
        }

        deployment.EngineUpdateId = outcome.EngineUpdateId;
        deployment.LogTail = outcome.LogTail is { Length: > 0 } log ? GeneratedSecrets.Redact(log, secrets, EnvironmentLimits.LogTail) : null; // PRD D5: redacted before it is stored, then cut to its end
        if (!outcome.Succeeded)
        {
            return await FailAsync(environment, deployment, outcome.FailureCode ?? "Environments.Engine.Failed", outcome.FailureText ?? "The engine reported a failure.", secrets, cancellationToken).ConfigureAwait(false);
        }

        Finish(deployment, DeploymentStates.Succeeded, null, null);
        environment.ObservedState = ObservedStates.Running;
        environment.ObservedAt = _time.GetUtcNow();
        environment.ObservationNote = null;
        environment.UpdatedAt = _time.GetUtcNow();
        EnvironmentsEvents.Publish(_outbox, EnvironmentsEvents.DeploymentSucceeded, environment, deployment);
        EnvironmentsEvents.Publish(_outbox, EnvironmentsEvents.EnvironmentReady, environment);
        await _unit.CommitAsync(cancellationToken).ConfigureAwait(false);
        return true;
    }

    // PRD D6: before the first deployment (and again on every one: both calls are safe to repeat) the environment's database and login exist. A failure fails the deployment.
    private async Task<DatabaseInput?> EnsureDatabaseAsync(Environment environment, IReadOnlyDictionary<string, string> secrets, CancellationToken cancellationToken)
    {
        if (environment.DatabaseName is not { } name || environment.DatabaseLogin is not { } login)
        {
            return null;
        }

        var settings = await _configuration.GetDatabaseAsync(cancellationToken).ConfigureAwait(false)
            ?? throw new DatabaseAdminException("Environments.Database.NotConfigured", "The template needs a database: set the settings Environments.Database.Address and Environments.Database.Network.");
        if (!secrets.TryGetValue(ComposeRenderer.DatabasePasswordSecret, out var password))
        {
            throw new DatabaseAdminException("Environments.Database.NoPassword", "The environment has no password for its database login.");
        }

        // The stored generated secret is the authority: the login's password is set to it on every deployment, so a password changed at the server by hand is overwritten.
        var collation = await _configuration.GetDatabaseCollationAsync(cancellationToken).ConfigureAwait(false);
        await _database.EnsureAsync(new DatabaseSpec(name, login, password, collation), cancellationToken).ConfigureAwait(false);
        return new DatabaseInput(settings.Server, settings.Network, name, login);
    }

    private async Task<bool> FailAsync(Environment environment, Deployment deployment, string code, string text, IReadOnlyDictionary<string, string> secrets, CancellationToken cancellationToken)
    {
        Finish(deployment, DeploymentStates.Failed, code, GeneratedSecrets.Redact(text, secrets, EnvironmentLimits.FailureSummary));
        environment.ObservedState = ObservedStates.Failed;
        environment.UpdatedAt = _time.GetUtcNow();
        if (deployment.Reason == DeploymentReasons.Create)
        {
            // PRD D3: when the first deployment fails, the system stops the environment, so one failed create cannot hold the place for everyone. It stays, with the failure, for diagnosis, and can be started.
            environment.WantedState = WantedStates.Stopped;
            environment.StoppedAt = environment.UpdatedAt;
        }

        EnvironmentsEvents.Publish(_outbox, EnvironmentsEvents.DeploymentFailed, environment, deployment);
        EnvironmentsEvents.Publish(_outbox, EnvironmentsEvents.EnvironmentFailed, environment);
        await _unit.CommitAsync(cancellationToken).ConfigureAwait(false);
        return false;
    }

    // PRD E4: the engine's state is only observed. A failed last deployment keeps the environment failed until a deployment succeeds, even while containers of an earlier one still run.
    private async Task<int> ObserveAsync(IReadOnlyList<Environment> living, CancellationToken cancellationToken)
    {
        var observed = 0;
        foreach (var environment in living.Where(static e => e.WantedState == WantedStates.Running && e.DestroyedAt is null))
        {
            var deployments = await _store.DeploymentsAsync(environment.Id, cancellationToken).ConfigureAwait(false);
            if (deployments.Count == 0 || deployments[0].State is DeploymentStates.Queued or DeploymentStates.Building)
            {
                continue;
            }

            try
            {
                var oneTime = EnvironmentService.DefinitionOf(environment).Components.Where(static c => c.IsOneTime).Select(static c => c.Name).ToList();
                var state = await _engine.GetStateAsync(environment.EngineStackName, oneTime, cancellationToken).ConfigureAwait(false);
                environment.ObservedState = deployments[0].State == DeploymentStates.Failed ? ObservedStates.Failed : state;
                environment.ObservedAt = _time.GetUtcNow();
                environment.ObservationNote = null;
                observed++;
            }
            catch (EngineException failure)
            {
                environment.ObservationNote = GeneratedSecrets.Redact("Status: " + failure.Message, Secrets(environment), EnvironmentLimits.ObservationNote);
            }

            await _unit.CommitAsync(cancellationToken).ConfigureAwait(false);
        }

        return observed;
    }

    private IReadOnlyDictionary<string, string> Secrets(Environment environment)
        => environment.ProtectedSecret is null ? new Dictionary<string, string>() : _secrets.Reveal(environment.Id, environment.ProtectedSecret) ?? new Dictionary<string, string>();

    private void Finish(Deployment deployment, string state, string? code, string? summary)
    {
        var now = _time.GetUtcNow();
        deployment.State = state;
        deployment.WaitingFor = null;
        deployment.FailureCode = code;
        deployment.FailureSummary = summary;
        deployment.FinishedAt = now;
        deployment.UpdatedAt = now;
    }
}

/// <summary>The job <c>Environments.Work</c> (spec/jobs.md): one run of <see cref="EnvironmentWorker"/> in the bound tenant, every minute.</summary>
public sealed class WorkJob : IJob
{
    /// <summary>The job's name in the manifest.</summary>
    public const string Name = "Environments.Work";

    private readonly EnvironmentWorker _worker;

    /// <summary>Creates the job.</summary>
    public WorkJob(EnvironmentWorker worker)
    {
        ArgumentNullException.ThrowIfNull(worker);
        _worker = worker;
    }

    /// <inheritdoc />
    public async Task RunAsync(JobContext context, CancellationToken cancellationToken) => await _worker.RunAsync(cancellationToken).ConfigureAwait(false);
}
