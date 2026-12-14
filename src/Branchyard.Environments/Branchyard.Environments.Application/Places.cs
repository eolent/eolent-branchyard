using System;
using System.Collections.Generic;
using System.Linq;
using Branchyard.Environments.Domain;
using Environment = Branchyard.Environments.Domain.Environment;

namespace Branchyard.Environments.Application;

/// <summary>
/// The places of the running limit (PRD D7, ERD section 5). An environment holds a place by <see cref="Environment.HoldsPlace"/>, except one whose request waits for capacity: a place is counted only after it
/// was granted. Only the worker grants places, and the job runs one at a time, so two requests can never both take the last one (PRD X2): a create or a start only joins the queue.
/// </summary>
public static class Places
{
    /// <summary>The environments that hold a place, given the environments that wait for one.</summary>
    public static IReadOnlyList<Environment> Holders(IEnumerable<Environment> living, IReadOnlySet<Guid> waiting)
    {
        ArgumentNullException.ThrowIfNull(living);
        ArgumentNullException.ThrowIfNull(waiting);
        return [.. living.Where(e => e.HoldsPlace && (!waiting.Contains(e.Id) || StillRuns(e)))];
    }

    /// <summary>Whether containers of the environment may still run: one that waits for a place (a stop that was asked for was taken back by a start before the worker ran) still holds it.</summary>
    public static bool StillRuns(Environment environment)
    {
        ArgumentNullException.ThrowIfNull(environment);
        return environment.ObservedState is ObservedStates.Running or ObservedStates.Degraded; // "creating" is the state of a new environment that never ran, and of one that is being built, which was granted already
    }

    /// <summary>The queued deployments that wait for capacity, oldest request first: the queue of PRD D7.</summary>
    public static IReadOnlyList<Deployment> Queue(IEnumerable<Deployment> unfinished)
    {
        ArgumentNullException.ThrowIfNull(unfinished);
        return [.. unfinished.Where(static d => d.State == DeploymentStates.Queued && d.WaitingFor == DeploymentWaits.Capacity).OrderBy(static d => d.RequestedAt).ThenBy(static d => d.Id)];
    }
}
