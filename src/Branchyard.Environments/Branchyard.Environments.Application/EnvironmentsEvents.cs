using System;
using Branchyard.Environments.Domain;
using Eolent.Kernel.Outbox;
using Environment = Branchyard.Environments.Domain.Environment;

namespace Branchyard.Environments.Application;

/// <summary>The events of the module (PRD section 7). They carry ids, states and the host name, never the name of a person, a secret or the text of a rendering.</summary>
public static class EnvironmentsEvents
{
    /// <summary>An environment was created.</summary>
    public const string EnvironmentCreated = "environments.environment.created";

    /// <summary>The first or a later deployment of an environment succeeded: its components are up.</summary>
    public const string EnvironmentReady = "environments.environment.ready";

    /// <summary>A deployment of an environment failed.</summary>
    public const string EnvironmentFailed = "environments.environment.failed";

    /// <summary>The engine confirmed that the containers of an environment are stopped.</summary>
    public const string EnvironmentStopped = "environments.environment.stopped";

    /// <summary>A stopped environment was started (its deployment is queued).</summary>
    public const string EnvironmentStarted = "environments.environment.started";

    /// <summary>An environment stops within one workday.</summary>
    public const string EnvironmentExpiring = "environments.environment.expiring";

    /// <summary>The life of an environment was extended.</summary>
    public const string EnvironmentExtended = "environments.environment.extended";

    /// <summary>An environment is kept running without an expiry (PRD E9).</summary>
    public const string EnvironmentKept = "environments.environment.kept";

    /// <summary>An environment is no longer kept: it expires again.</summary>
    public const string EnvironmentReleased = "environments.environment.released";

    /// <summary>An environment was destroyed: its containers, stack, clones and database are gone.</summary>
    public const string EnvironmentDestroyed = "environments.environment.destroyed";

    /// <summary>A deployment began to build.</summary>
    public const string DeploymentStarted = "environments.deployment.started";

    /// <summary>A deployment succeeded.</summary>
    public const string DeploymentSucceeded = "environments.deployment.succeeded";

    /// <summary>A deployment failed.</summary>
    public const string DeploymentFailed = "environments.deployment.failed";

    /// <summary>The data disk of the engine's server crossed the warning line (PRD M5).</summary>
    public const string EngineDiskWarning = "environments.engine.disk-warning";

    /// <summary>The comparison of the engine with the records found differences after a run that found none (PRD M6).</summary>
    public const string EngineDifferences = "environments.engine.differences";

    /// <summary>A part of the daily cleaning failed after a run in which it did not (PRD M6).</summary>
    public const string EngineCleaningFailed = "environments.engine.cleaning-failed";

    internal static void Publish(IOutbox outbox, string type, Environment environment)
        => outbox.Publish(type, new EnvironmentEventData(environment.Id, environment.HostName, environment.WantedState, environment.ObservedState), environment.Id.ToString());

    internal static void Publish(IOutbox outbox, string type, Environment environment, Deployment deployment)
        => outbox.Publish(type, new DeploymentEventData(deployment.Id, environment.Id, environment.HostName, deployment.State, deployment.Reason), deployment.Id.ToString());
}

/// <summary>The data of an environment event.</summary>
/// <param name="EnvironmentId">The environment.</param>
/// <param name="HostName">Its host name.</param>
/// <param name="WantedState">What is wanted: running, stopped or destroyed.</param>
/// <param name="ObservedState">What the engine last showed.</param>
public sealed record EnvironmentEventData(Guid EnvironmentId, string HostName, string WantedState, string ObservedState);

/// <summary>The data of a deployment event.</summary>
/// <param name="DeploymentId">The deployment.</param>
/// <param name="EnvironmentId">Its environment.</param>
/// <param name="HostName">The environment's host name.</param>
/// <param name="State">The deployment's state.</param>
/// <param name="Reason">Why it was made: create, redeploy or start.</param>
public sealed record DeploymentEventData(Guid DeploymentId, Guid EnvironmentId, string HostName, string State, string Reason);

/// <summary>The data of the disk warning (PRD M5): which disk and how full. No address, no name of a person.</summary>
/// <param name="Mount">The mount of the disk.</param>
/// <param name="UsedGb">The gigabytes used.</param>
/// <param name="TotalGb">The gigabytes in all.</param>
/// <param name="Percent">The share used, in percent, with one decimal.</param>
public sealed record EngineDiskWarningData(string Mount, double UsedGb, double TotalGb, double Percent);

/// <summary>The data of the differences event (PRD M6): how many, never the names.</summary>
/// <param name="OnlyInEngine">How many stacks and clones only the engine has.</param>
/// <param name="OnlyInRecords">How many stacks and clones only the records have.</param>
public sealed record EngineDifferencesData(int OnlyInEngine, int OnlyInRecords);

/// <summary>The data of the cleaning-failed event (PRD M6): which part failed, never the engine's text.</summary>
/// <param name="Part">Prune (images and build cache) or disk (the measure).</param>
public sealed record EngineCleaningFailedData(string Part);
