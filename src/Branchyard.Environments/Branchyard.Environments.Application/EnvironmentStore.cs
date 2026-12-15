using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using Branchyard.Environments.Domain;
using Environment = Branchyard.Environments.Domain.Environment;

namespace Branchyard.Environments.Application;

/// <summary>The position after which the next page starts: the last item of the previous page.</summary>
/// <param name="CreatedAt">When the last item was created.</param>
/// <param name="Id">Its identifier, which breaks ties between items of the same instant.</param>
public sealed record EnvironmentPosition(DateTimeOffset CreatedAt, Guid Id);

/// <summary>A page of a list, newest first.</summary>
/// <param name="Items">The items of the page, at most the limit.</param>
/// <param name="HasMore">Whether more items follow the last one.</param>
public sealed record EnvironmentPage(IReadOnlyList<Environment> Items, bool HasMore);

/// <summary>The persistence the use cases need. The Infrastructure layer implements it; the application layer knows nothing of the database.</summary>
public interface IEnvironmentStore
{
    /// <summary>One tracked environment of the current tenant, or null.</summary>
    Task<Environment?> GetAsync(Guid id, CancellationToken cancellationToken);

    /// <summary>The environments with these ids (not tracked).</summary>
    Task<IReadOnlyList<Environment>> GetManyAsync(IReadOnlyCollection<Guid> ids, CancellationToken cancellationToken);

    /// <summary>The environments whose name contains the text (the case does not matter), at most <paramref name="limit"/>.</summary>
    Task<IReadOnlyList<Environment>> SearchAsync(string text, int limit, CancellationToken cancellationToken);

    /// <summary>A page of the current tenant's environments, newest first, after <paramref name="after"/> when given; destroyed ones only when <paramref name="includeDestroyed"/>.</summary>
    Task<EnvironmentPage> ListAsync(int limit, EnvironmentPosition? after, bool includeDestroyed, CancellationToken cancellationToken);

    /// <summary>The environments that are not destroyed (they hold their name and host name, PRD E2), tracked.</summary>
    Task<IReadOnlyList<Environment>> LivingAsync(CancellationToken cancellationToken);

    /// <summary>The deployments of an environment, newest first, tracked.</summary>
    Task<IReadOnlyList<Deployment>> DeploymentsAsync(Guid environmentId, CancellationToken cancellationToken);

    /// <summary>The deployments of all environments that are queued or building, oldest request first, tracked (the queue of PRD D1, D8).</summary>
    Task<IReadOnlyList<Deployment>> UnfinishedAsync(CancellationToken cancellationToken);

    /// <summary>At most <paramref name="limit"/> deployments that still hold a log tail and finished before <paramref name="cutoff"/>, oldest first (PRD M3).</summary>
    Task<IReadOnlyList<Deployment>> WithLogTailFinishedBeforeAsync(DateTimeOffset cutoff, int limit, CancellationToken cancellationToken);

    /// <summary>One deployment of an environment, or null.</summary>
    Task<Deployment?> DeploymentAsync(Guid environmentId, Guid deploymentId, CancellationToken cancellationToken);

    /// <summary>The tenant's engine report, or null before the first run (PRD M1).</summary>
    Task<EngineReport?> EngineReportAsync(CancellationToken cancellationToken);

    /// <summary>Starts tracking the first engine report; the unit of work saves it.</summary>
    void Add(EngineReport entity);

    /// <summary>Starts tracking a new environment; the unit of work saves it.</summary>
    void Add(Environment entity);

    /// <summary>Starts tracking a new deployment; the unit of work saves it.</summary>
    void Add(Deployment entity);
}
