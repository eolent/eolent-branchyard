using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using Eolent.Kernel.Errors;
using Eolent.Kernel.Persistence;
using Microsoft.Extensions.DependencyInjection;

namespace Branchyard.Sources.Application;

/// <summary>
/// The poll (PRD R1 to R4, R7, H7; ERD section 7): which sources and projects, in which order, and what one failure does to the rest. Every step runs in a scope of its own (see <see cref="PollSteps"/>),
/// in the tenant of the caller, which flows into the new scopes. The job and the refresh operations call it.
/// </summary>
public sealed class PollService
{
    private readonly IServiceScopeFactory _scopes;

    /// <summary>Creates the service.</summary>
    public PollService(IServiceScopeFactory scopes)
    {
        ArgumentNullException.ThrowIfNull(scopes);
        _scopes = scopes;
    }

    /// <summary>Polls every pollable source (PRD R1). A failing source or project does not stop the others (PRD R4).</summary>
    public async Task<IReadOnlyList<SourcePollResult>> PollAllAsync(CancellationToken cancellationToken)
    {
        IReadOnlyList<Guid> sources;
        using (var scope = _scopes.CreateScope())
        {
            sources = await scope.ServiceProvider.GetRequiredService<PollSteps>().PollableSourcesAsync(cancellationToken).ConfigureAwait(false);
        }

        var results = new List<SourcePollResult>();
        foreach (var sourceId in sources)
        {
            cancellationToken.ThrowIfCancellationRequested();
            try
            {
                var result = await PollSourceAsync(sourceId, throttle: false, onlyProject: null, cancellationToken).ConfigureAwait(false);
                if (result is not null)
                {
                    results.Add(result);
                }
            }
            catch (Exception exception) when (exception is ConcurrencyConflictException or UniqueViolationException or EolentUnavailableException)
            {
                // A write of this source's poll lost a race (someone changed the source or a project meanwhile) or the database was unavailable: this source waits for the next run, the others go on (PRD R4).
                results.Add(new SourcePollResult(sourceId, 0, 0, 0, 0, CodeHostFailures.Failed, 0, 0, 0));
            }
        }

        return results;
    }

    /// <summary>
    /// Polls one source, or one project of it. A person's refresh passes <paramref name="throttle"/> (PRD R7: refused when the source was polled less than ten seconds ago). Answers null when the source
    /// cannot be polled (not active, no credential).
    /// </summary>
    public async Task<SourcePollResult?> PollSourceAsync(Guid sourceId, bool throttle, Guid? onlyProject, CancellationToken cancellationToken)
    {
        PollSteps.Start? start;
        using (var scope = _scopes.CreateScope())
        {
            start = await scope.ServiceProvider.GetRequiredService<PollSteps>().BeginAsync(sourceId, throttle, onlyProject, cancellationToken).ConfigureAwait(false);
        }

        if (start is null)
        {
            return null;
        }

        string? failure = null;
        int polled = 0, failed = 0, skipped = 0, left = start.ProjectIds.Count, created = 0, updated = 0, closed = 0;
        if (start.Connection is null)
        {
            // The stored credential cannot be read (its key is gone or the text is damaged): the same answer as a host that refuses it.
            failure = CodeHostFailures.Unauthorised;
        }
        else
        {
            foreach (var projectId in start.ProjectIds)
            {
                cancellationToken.ThrowIfCancellationRequested();
                ProjectPollOutcome outcome;
                using (var scope = _scopes.CreateScope())
                {
                    outcome = await scope.ServiceProvider.GetRequiredService<PollSteps>().PollProjectAsync(projectId, start.Connection, start.Budget, cancellationToken).ConfigureAwait(false);
                }

                if (outcome.Status == ProjectPollStatus.OutOfBudget)
                {
                    if (polled + failed + skipped == 0)
                    {
                        // It was first and still did not fit, so it never will: mark the attempt, or it stays first in every poll and starves the others (PRD H7).
                        await RecordAsync(projectId, PollErrors.OverBudget, cancellationToken).ConfigureAwait(false);
                        failed++;
                        left--;
                    }

                    break; // the rest keep their older times and are the first of the next poll (PRD H7)
                }

                left--;
                switch (outcome.Status)
                {
                    case ProjectPollStatus.Ok:
                        polled++;
                        (created, updated, closed) = (created + outcome.Created, updated + outcome.Updated, closed + outcome.Closed);
                        break;
                    case ProjectPollStatus.Skipped:
                        skipped++;
                        break;
                    default:
                        failed++;
                        failure ??= outcome.Failure;
                        await RecordAsync(projectId, PollErrors.Text(outcome.Failure!), cancellationToken).ConfigureAwait(false);

                        if (PollErrors.IsSourceWide(outcome.Failure!))
                        {
                            // The host is down, refuses us or asks to slow down: asking for every other repository would only repeat it (PRD H5).
                            goto finish;
                        }

                        break;
                }
            }
        }

    finish:
        using (var scope = _scopes.CreateScope())
        {
            await scope.ServiceProvider.GetRequiredService<PollSteps>().FinishAsync(sourceId, failure, onlyProject is null, cancellationToken).ConfigureAwait(false);
        }

        return new SourcePollResult(sourceId, polled, failed, skipped, left, failure, created, updated, closed);
    }

    private async Task RecordAsync(Guid projectId, string error, CancellationToken cancellationToken)
    {
        try
        {
            using var scope = _scopes.CreateScope();
            await scope.ServiceProvider.GetRequiredService<PollSteps>().RecordProjectFailureAsync(projectId, error, cancellationToken).ConfigureAwait(false);
        }
        catch (Exception exception) when (exception is ConcurrencyConflictException or UniqueViolationException)
        {
            // Someone changed the project meanwhile; the next poll records its own result.
        }
    }
}
