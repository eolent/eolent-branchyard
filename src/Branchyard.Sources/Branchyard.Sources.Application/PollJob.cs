using System;
using System.Threading;
using System.Threading.Tasks;
using Eolent.Kernel.Jobs;
using Microsoft.Extensions.Logging;

namespace Branchyard.Sources.Application;

/// <summary>
/// The job <c>Sources.Poll</c> (spec/jobs.md). It runs once, in the bound tenant of the module, with that tenant's context. It runs on the schedule "*/2 6-21 * * 1-5" (Europe/Berlin, calendar workingDays).
/// </summary>
/// <remarks>
/// Do the work through the module's services and save through the unit of work, so validation, events and audit apply (the changes are audited with the <c>system</c> actor naming the job).
/// The work must be safe to run again for the same occurrence (upsert on a natural key, pass an outside service's idempotency key): an attempt that was interrupted runs again. Observe the
/// cancellation token: it is cancelled at the job's timeout and when the application stops.
/// </remarks>
public sealed partial class PollJob : IJob
{
    /// <summary>The job's name in the manifest.</summary>
    public const string Name = "Sources.Poll";

    private readonly PollService _poll;
    private readonly ILogger<PollJob> _logger;

    /// <summary>Creates the job.</summary>
    public PollJob(PollService poll, ILogger<PollJob> logger)
    {
        ArgumentNullException.ThrowIfNull(poll);
        ArgumentNullException.ThrowIfNull(logger);
        (_poll, _logger) = (poll, logger);
    }

    /// <inheritdoc />
    public async Task RunAsync(JobContext context, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(context);

        // Reads the whole current list of every followed project, so a run that was cut short or repeated changes nothing the first did not (PRD R3, H5). Failures are written on the rows (PRD R4), not thrown:
        // a host that is down for hours is normal, and the next run catches up.
        var results = await _poll.PollAllAsync(cancellationToken).ConfigureAwait(false);
        foreach (var result in results)
        {
            LogPolled(_logger, result.SourceId, result.ProjectsPolled, result.ProjectsFailed, result.ProjectsSkipped, result.ProjectsLeft, result.Failure ?? "none", result.Created, result.Updated, result.Closed);
        }
    }

    [LoggerMessage(Level = LogLevel.Information, Message = "Polled source {SourceId}: {Polled} projects read, {Failed} failed, {Skipped} skipped, {Left} left; failure {Failure}; pull requests {Created} new, {Updated} changed, {Closed} closed")]
    private static partial void LogPolled(ILogger logger, Guid sourceId, int polled, int failed, int skipped, int left, string failure, int created, int updated, int closed);
}
