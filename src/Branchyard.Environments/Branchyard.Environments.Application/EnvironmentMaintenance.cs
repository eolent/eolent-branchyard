using System;
using System.Threading;
using System.Threading.Tasks;
using Eolent.Kernel.Jobs;
using Eolent.Kernel.Persistence;

namespace Branchyard.Environments.Application;

/// <summary>The maintenance of the module (PRD M3): every workday morning the log tail of every deployment that finished more than <c>Environments.LogRetentionDays</c> days ago is cleared. Nothing else of the deployment changes.</summary>
public sealed class EnvironmentMaintenance
{
    private readonly IEnvironmentStore _store;
    private readonly IUnitOfWork _unit;
    private readonly TimeProvider _time;
    private readonly IEnvironmentsConfiguration _configuration;

    /// <summary>Creates the maintenance.</summary>
    public EnvironmentMaintenance(IEnvironmentStore store, IUnitOfWork unit, TimeProvider time, IEnvironmentsConfiguration configuration)
    {
        _store = store ?? throw new ArgumentNullException(nameof(store));
        _unit = unit ?? throw new ArgumentNullException(nameof(unit));
        _time = time ?? throw new ArgumentNullException(nameof(time));
        _configuration = configuration ?? throw new ArgumentNullException(nameof(configuration));
    }

    /// <summary>The most tails cleared in one commit: a long gap is worked off page by page, so one run never holds them all in memory.</summary>
    public const int PageSize = 50;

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

/// <summary>The job <c>Environments.Maintenance</c> (PRD M3): one run of <see cref="EnvironmentMaintenance"/> in the bound tenant, every workday morning.</summary>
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
    public async Task RunAsync(JobContext context, CancellationToken cancellationToken) => _ = await _maintenance.ClearLogTailsAsync(cancellationToken).ConfigureAwait(false);
}
