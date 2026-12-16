using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using Branchyard.Environments.Application.Engine;
using Branchyard.Environments.Domain;
using Eolent.Kernel.Identifiers;
using Eolent.Kernel.Jobs;
using Eolent.Kernel.Outbox;
using Eolent.Kernel.Persistence;

namespace Branchyard.Environments.Application;

/// <summary>One thing the engine and the records disagree about (PRD M1): <c>kind</c> is <c>stack</c> or <c>clone</c>.</summary>
public sealed record ReportItem(string Kind, string Name, Guid? EnvironmentId);

/// <summary>The maintenance of the module (PRD M1, M3): every workday morning the log tail of every deployment that finished more than <c>Environments.LogRetentionDays</c> days ago is cleared. Nothing else of the deployment changes.</summary>
public sealed partial class EnvironmentMaintenance
{
    private readonly IEnvironmentStore _store;
    private readonly IUnitOfWork _unit;
    private readonly TimeProvider _time;
    private readonly IEnvironmentsConfiguration _configuration;
    private readonly IEnvironmentEngine _engine;
    private readonly IIdGenerator _ids;
    private readonly IOutbox _outbox;

    /// <summary>Creates the maintenance.</summary>
    public EnvironmentMaintenance(IEnvironmentStore store, IUnitOfWork unit, TimeProvider time, IEnvironmentsConfiguration configuration, IEnvironmentEngine engine, IIdGenerator ids, IOutbox outbox)
    {
        _store = store ?? throw new ArgumentNullException(nameof(store));
        _unit = unit ?? throw new ArgumentNullException(nameof(unit));
        _time = time ?? throw new ArgumentNullException(nameof(time));
        _configuration = configuration ?? throw new ArgumentNullException(nameof(configuration));
        _engine = engine ?? throw new ArgumentNullException(nameof(engine));
        _ids = ids ?? throw new ArgumentNullException(nameof(ids));
        _outbox = outbox ?? throw new ArgumentNullException(nameof(outbox));
    }

    /// <summary>
    /// Asks the engine one read-only question (the disks of its server, which also proves the server named in the settings) to show whether the connection works (PRD M4). It changes nothing and stores nothing.
    /// An <see cref="EngineException"/> is an answer, with its stable code and never the engine's text; any other failure is not hidden.
    /// </summary>
    public async Task<EngineTestResult> TestEngineAsync(CancellationToken cancellationToken)
    {
        try
        {
            var disks = await _engine.DisksAsync(cancellationToken).ConfigureAwait(false);
            return new EngineTestResult(true, null, disks.Count);
        }
        catch (EngineException failure)
        {
            return new EngineTestResult(false, failure.Code, 0);
        }
    }

    /// <summary>The most tails cleared in one commit: a long gap is worked off page by page, so one run never holds them all in memory.</summary>
    public const int PageSize = 50;

    private async Task<EngineReport> ReportRowAsync(DateTimeOffset now, CancellationToken cancellationToken)
    {
        var report = await _store.EngineReportAsync(cancellationToken).ConfigureAwait(false);
        if (report is null)
        {
            report = new EngineReport { Id = _ids.NewId(), CreatedAt = now };
            _store.Add(report);
        }

        return report;
    }

    /// <summary>
    /// The cleaning of the engine (PRD M2): asks it to remove the images no container uses and the build cache, then measures the data disk (the setting <c>Environments.Komodo.DataMount</c>, else the largest disk) and keeps both results in the report.
    /// Each part reports its own failure; an engine that cannot be reached is a message in the report, not a failed job. The warning is the disk over 80 % full.
    /// </summary>
    public async Task<EngineReport> CleanEngineAsync(CancellationToken cancellationToken)
    {
        var now = _time.GetUtcNow();
        string? pruneError = null;
        string? diskError = null;
        EngineDisk? disk = null;
        var pruned = false;
        var building = (await _store.UnfinishedAsync(cancellationToken).ConfigureAwait(false)).Any(static d => d.State == DeploymentStates.Building);
        if (building)
        {
            // The cache a build is using must not be removed under it: the cleaning of the day waits for the next one. It is not a failure, so no error is kept: prunedAt keeps the date of the last cleaning.
            // The check is best effort (a build may start a moment after it; the worst case is that it fetches layers again, since Docker does not remove cache that a running build holds).
        }
        else
        {
            try
            {
                await _engine.PruneAsync(cancellationToken).ConfigureAwait(false);
                pruned = true;
            }
            catch (EngineException failure)
            {
                pruneError = Cut(failure.Message);
            }
        }

        try
        {
            // After the prune, so the measure shows what the cleaning left.
            var disks = await _engine.DisksAsync(cancellationToken).ConfigureAwait(false);
            var mount = await _configuration.GetDataMountAsync(cancellationToken).ConfigureAwait(false);
            disk = disks.FirstOrDefault(d => string.Equals(d.Mount, mount, StringComparison.Ordinal)) ?? disks.OrderByDescending(static d => d.TotalGb).FirstOrDefault();
            diskError = disk is null ? "The engine's server reports no disk." : disk.TotalGb > 0 ? null : "The engine's server reports a disk without a size.";
        }
        catch (EngineException failure)
        {
            diskError = Cut(failure.Message);
        }

        var report = await ReportRowAsync(now, cancellationToken).ConfigureAwait(false);
        report.UpdatedAt = now;
        var wasWarning = report.DiskWarning;
        var hadPruneError = report.PruneError is not null;
        var hadDiskError = report.DiskError is not null;
        if (pruned)
        {
            report.PrunedAt = now;
        }

        report.PruneError = pruneError;
        report.DiskError = diskError;
        var measured = diskError is null ? disk : null;
        report.DiskMount = measured?.Mount;
        report.DiskUsedGb = measured?.UsedGb;
        report.DiskTotalGb = measured?.TotalGb;
        if (measured is not null && report.DiskWarning && !wasWarning)
        {
            // Once when the disk crosses the line (PRD M5); while it stays over, the report page shows it. A failed measure changes nothing and sends nothing.
            _outbox.Publish(EnvironmentsEvents.EngineDiskWarning, new EngineDiskWarningData(measured.Mount, measured.UsedGb, measured.TotalGb, Math.Round(report.DiskPercent ?? 0, 1)), report.Id.ToString());
        }

        // Once when a part starts to fail (PRD M6); while it keeps failing the report page shows the error.
        if (pruneError is not null && !hadPruneError)
        {
            _outbox.Publish(EnvironmentsEvents.EngineCleaningFailed, new EngineCleaningFailedData("prune"), report.Id + ":prune");
        }

        if (diskError is not null && !hadDiskError)
        {
            _outbox.Publish(EnvironmentsEvents.EngineCleaningFailed, new EngineCleaningFailedData("disk"), report.Id + ":disk");
        }

        await _unit.CommitAsync(cancellationToken).ConfigureAwait(false);
        return report;
    }

    private static string Cut(string text) => text.Length <= EnvironmentLimits.FailureSummary ? text : text[..EnvironmentLimits.FailureSummary];

    private static bool IsDeployed(Domain.Environment e) => e.WantedState != WantedStates.Destroyed && e.ObservedState is ObservedStates.Running or ObservedStates.Degraded or ObservedStates.Stopped;

    /// <summary>Clears the log tails that are past their retention, a page at a time. Safe to run again: a cleared tail is not found again. Returns how many were cleared.</summary>
    public async Task<int> ClearLogTailsAsync(CancellationToken cancellationToken)
    {
        var now = _time.GetUtcNow();
        var cutoff = now.AddDays(-await _configuration.GetLogRetentionDaysAsync(cancellationToken).ConfigureAwait(false));
        var total = 0;
        while (true)
        {
            var page = await _store.WithLogTailFinishedBeforeAsync(cutoff, PageSize, cancellationToken).ConfigureAwait(false);
            foreach (var deployment in page)
            {
                deployment.LogTail = null;
                deployment.LogTailClearedAt = now;
                deployment.UpdatedAt = now;
            }

            if (page.Count == 0)
            {
                return total;
            }

            await _unit.CommitAsync(cancellationToken).ConfigureAwait(false);
            total += page.Count;
        }
    }
}

public sealed partial class EnvironmentMaintenance
{
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);

    /// <summary>
    /// Compares what the engine has under Branchyard's names with the records and keeps the result as the tenant's report (PRD M1). It reports and never deletes. A stack or a clone the engine has and no environment that
    /// still exists owns is only in the engine; a stack or a build clone of an environment that was deployed, is not destroyed and is not failed, and that the engine lacks, is only in the records. When the engine cannot be read (an <c>EngineException</c>: unreachable, refused, an answer that is not a list) the report says so and keeps no lists; any other failure fails the job run and the report keeps the previous run.
    /// </summary>
    public async Task<EngineReport> ReconcileAsync(CancellationToken cancellationToken)
    {
        var onlyInEngine = new List<ReportItem>();
        var onlyInRecords = new List<ReportItem>();
        string? error = null;
        IReadOnlyList<Domain.Environment> living = [];
        try
        {
            // The records are read before and after the listing. What the engine shows was made after its record, so the later read has it (a create in between is not an orphan); an environment removed in between was there in the earlier read
            // (the worker removes it at the engine first and marks it destroyed after), so its names stay known. A name is an orphan only when neither read owns it.
            var before = await _store.LivingAsync(cancellationToken).ConfigureAwait(false);
            var deployedBefore = before.Where(static e => IsDeployed(e)).Select(static e => e.Id).ToHashSet(); // taken now: the entities may be the same objects in the later read
            var inventory = await _engine.ListAsync(cancellationToken).ConfigureAwait(false);
            living = await _store.LivingAsync(cancellationToken).ConfigureAwait(false);
            var owners = living.Concat(before);
            var knownStacks = owners.Select(static e => e.EngineStackName).ToHashSet(StringComparer.Ordinal);
            var knownClones = owners.SelectMany(static e => EnvironmentService.DefinitionOf(e).Components.Where(static c => c.Kind == "build").Select(c => EnvironmentService.CloneName(e, c.Name))).ToHashSet(StringComparer.Ordinal);
            onlyInEngine.AddRange(inventory.Stacks.Where(n => !knownStacks.Contains(n)).Select(static n => new ReportItem("stack", n, null)));
            onlyInEngine.AddRange(inventory.Clones.Where(n => !knownClones.Contains(n)).Select(static n => new ReportItem("clone", n, null)));
            // Missing is judged only for what was deployed in both reads: one that finished deploying during the listing, or was removed during it, is not missing.
            foreach (var environment in living.Where(e => deployedBefore.Contains(e.Id) && IsDeployed(e)))
            {
                if (!inventory.Stacks.Contains(environment.EngineStackName, StringComparer.Ordinal))
                {
                    onlyInRecords.Add(new ReportItem("stack", environment.EngineStackName, environment.Id));
                }

                onlyInRecords.AddRange(EnvironmentService.DefinitionOf(environment).Components.Where(static c => c.Kind == "build").Select(c => EnvironmentService.CloneName(environment, c.Name))
                    .Where(n => !inventory.Clones.Contains(n, StringComparer.Ordinal)).Select(n => new ReportItem("clone", n, environment.Id)));
            }
        }
        catch (EngineException failure)
        {
            error = Cut(failure.Message);
            onlyInEngine.Clear();
            onlyInRecords.Clear();
        }

        var now = _time.GetUtcNow();
        var report = await ReportRowAsync(now, cancellationToken).ConfigureAwait(false);

        var hadDifferences = report.RanAt is not null && (report.OnlyInEngineJson != "[]" || report.OnlyInRecordsJson != "[]");
        report.RanAt = now;
        report.UpdatedAt = now;
        report.EngineError = error;
        report.OnlyInEngineJson = JsonSerializer.Serialize(onlyInEngine, Json);
        report.OnlyInRecordsJson = JsonSerializer.Serialize(onlyInRecords, Json);
        if (!hadDifferences && (onlyInEngine.Count > 0 || onlyInRecords.Count > 0))
        {
            // Once when differences appear (PRD M6). A run that cannot read the engine clears the lists, so differences found after such a gap are announced again.
            _outbox.Publish(EnvironmentsEvents.EngineDifferences, new EngineDifferencesData(onlyInEngine.Count, onlyInRecords.Count), report.Id.ToString());
        }

        await _unit.CommitAsync(cancellationToken).ConfigureAwait(false);
        return report;
    }
}

/// <summary>The job <c>Environments.Maintenance</c> (PRD M1, M3): one run of <see cref="EnvironmentMaintenance"/> in the bound tenant, every workday morning: the log tails first, then the report on the engine.</summary>
public sealed class MaintenanceJob : IJob
{
    /// <summary>The job's name in the manifest.</summary>
    public const string Name = "Environments.Maintenance";

    private readonly EnvironmentMaintenance _maintenance;

    /// <summary>Creates the job.</summary>
    public MaintenanceJob(EnvironmentMaintenance maintenance)
    {
        ArgumentNullException.ThrowIfNull(maintenance);
        _maintenance = maintenance;
    }

    /// <inheritdoc />
    public async Task RunAsync(JobContext context, CancellationToken cancellationToken)
    {
        // Three independent duties: a failure of one must not hide the others, so each runs and every failure is kept.
        var failures = new List<Exception>();
        foreach (var duty in new Func<Task>[] { () => _maintenance.ClearLogTailsAsync(cancellationToken), () => _maintenance.ReconcileAsync(cancellationToken), () => _maintenance.CleanEngineAsync(cancellationToken) })
        {
            try
            {
                await duty().ConfigureAwait(false);
            }
            catch (Exception failure) when (failure is not OperationCanceledException)
            {
                failures.Add(failure);
            }
        }

        if (failures.Count == 1)
        {
            System.Runtime.ExceptionServices.ExceptionDispatchInfo.Capture(failures[0]).Throw();
        }

        if (failures.Count > 1)
        {
            throw new AggregateException("More than one duty of the maintenance failed.", failures);
        }
    }
}

/// <summary>The answer of the test of the engine connection (PRD M4).</summary>
/// <param name="Success">Whether the engine answered.</param>
/// <param name="ErrorCode">A stable code (for example <c>Environments.Engine.Unauthorised</c>) when it did not.</param>
/// <param name="Disks">How many disks the engine's server reported.</param>
public sealed record EngineTestResult(bool Success, string? ErrorCode, int Disks);
