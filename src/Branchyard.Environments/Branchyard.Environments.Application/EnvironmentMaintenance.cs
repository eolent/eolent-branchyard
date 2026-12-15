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

    /// <summary>Creates the maintenance.</summary>
    public EnvironmentMaintenance(IEnvironmentStore store, IUnitOfWork unit, TimeProvider time, IEnvironmentsConfiguration configuration, IEnvironmentEngine engine, IIdGenerator ids)
    {
        _store = store ?? throw new ArgumentNullException(nameof(store));
        _unit = unit ?? throw new ArgumentNullException(nameof(unit));
        _time = time ?? throw new ArgumentNullException(nameof(time));
        _configuration = configuration ?? throw new ArgumentNullException(nameof(configuration));
        _engine = engine ?? throw new ArgumentNullException(nameof(engine));
        _ids = ids ?? throw new ArgumentNullException(nameof(ids));
    }

    /// <summary>The most tails cleared in one commit: a long gap is worked off page by page, so one run never holds them all in memory.</summary>
    public const int PageSize = 50;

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
            error = failure.Message.Length <= EnvironmentLimits.FailureSummary ? failure.Message : failure.Message[..EnvironmentLimits.FailureSummary];
            onlyInEngine.Clear();
            onlyInRecords.Clear();
        }

        var now = _time.GetUtcNow();
        var report = await _store.EngineReportAsync(cancellationToken).ConfigureAwait(false);
        if (report is null)
        {
            report = new EngineReport { Id = _ids.NewId(), CreatedAt = now };
            _store.Add(report);
        }

        report.RanAt = now;
        report.UpdatedAt = now;
        report.EngineError = error;
        report.OnlyInEngineJson = JsonSerializer.Serialize(onlyInEngine, Json);
        report.OnlyInRecordsJson = JsonSerializer.Serialize(onlyInRecords, Json);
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
        // Two independent duties: a failure of the first must not hide the second, so the report runs in any case.
        try
        {
            _ = await _maintenance.ClearLogTailsAsync(cancellationToken).ConfigureAwait(false);
        }
        catch (Exception first) when (first is not OperationCanceledException)
        {
            try
            {
                _ = await _maintenance.ReconcileAsync(cancellationToken).ConfigureAwait(false);
            }
            catch (Exception second) when (second is not OperationCanceledException)
            {
                throw new AggregateException("Both duties of the maintenance failed.", first, second);
            }

            System.Runtime.ExceptionServices.ExceptionDispatchInfo.Capture(first).Throw();
        }

        _ = await _maintenance.ReconcileAsync(cancellationToken).ConfigureAwait(false);
    }
}
