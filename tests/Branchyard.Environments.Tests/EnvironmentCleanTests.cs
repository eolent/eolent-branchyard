using System;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Branchyard.Environments.Application;
using Branchyard.Environments.Application.Engine;
using Branchyard.Environments.Domain;

namespace Branchyard.Environments.Tests;

/// <summary>The cleaning of the engine and the warning about its disk (PRD M2).</summary>
public sealed class EnvironmentCleanTests
{
    [Fact]
    [Trait("requirement", "M2")]
    public async Task M2_the_job_prunes_the_engine_and_keeps_the_use_of_the_data_disk_in_the_report()
    {
        var world = new World();

        var report = await world.Maintenance.CleanEngineAsync(CancellationToken.None);

        Assert.Equal(1, world.Engine.Pruned);
        Assert.Equal(world.Time.GetUtcNow(), report.PrunedAt);
        Assert.Null(report.PruneError);
        Assert.Equal(("/", 40d, 100d), (report.DiskMount, report.DiskUsedGb, report.DiskTotalGb));
        Assert.Equal(40, report.DiskPercent);
        Assert.False(report.DiskWarning);
        Assert.Null(report.RanAt); // the comparison has not run: the page says so
    }

    [Theory]
    [Trait("requirement", "M2")]
    [InlineData(80, false)]
    [InlineData(80.1, true)]
    [InlineData(95, true)]
    public async Task M2_a_data_disk_over_80_percent_full_raises_the_warning(double used, bool warning)
    {
        var world = new World();
        world.Engine.Disks.Clear();
        world.Engine.Disks.Add(new EngineDisk("/", used, 100));

        var report = await world.Maintenance.CleanEngineAsync(CancellationToken.None);

        Assert.Equal(warning, report.DiskWarning);
    }

    [Fact]
    [Trait("requirement", "M2")]
    public async Task M2_the_disk_is_the_one_of_the_setting_else_the_largest()
    {
        var world = new World();
        world.Engine.Disks.Clear();
        world.Engine.Disks.Add(new EngineDisk("/", 10, 100));
        world.Engine.Disks.Add(new EngineDisk("/data", 90, 200));
        world.Engine.Disks.Add(new EngineDisk("/boot", 1, 2));

        world.Configuration.DataMount = "/data";
        Assert.Equal("/data", (await world.Maintenance.CleanEngineAsync(CancellationToken.None)).DiskMount);

        world.Configuration.DataMount = "/nowhere";
        Assert.Equal("/data", (await world.Maintenance.CleanEngineAsync(CancellationToken.None)).DiskMount); // the largest
    }

    [Fact]
    [Trait("requirement", "M2")]
    public async Task M2_a_failed_prune_does_not_stop_the_measure_and_a_failed_measure_clears_the_old_disk()
    {
        var world = new World();
        await world.Maintenance.CleanEngineAsync(CancellationToken.None);
        var pruned = world.Time.GetUtcNow();

        world.Time.Advance(TimeSpan.FromDays(1));
        world.Engine.PruneFailure = new EngineException("Environments.Engine.PruneFailed", "docker said no");
        var report = await world.Maintenance.CleanEngineAsync(CancellationToken.None);
        Assert.Equal("docker said no", report.PruneError);
        Assert.Equal(pruned, report.PrunedAt); // the last success stays
        Assert.NotNull(report.DiskUsedGb);

        world.Engine.DisksFailure = new EngineException("Environments.Engine.Unreachable", "no stats");
        report = await world.Maintenance.CleanEngineAsync(CancellationToken.None);
        Assert.Equal("no stats", report.DiskError);
        Assert.Null(report.DiskUsedGb);
        Assert.False(report.DiskWarning);
    }

    [Fact]
    [Trait("requirement", "M2")]
    public async Task M2_the_cleaning_and_the_comparison_share_one_row_and_each_keeps_its_own_part()
    {
        var world = new World();
        await world.Maintenance.CleanEngineAsync(CancellationToken.None);
        var first = world.Store.Report;
        world.Time.Advance(TimeSpan.FromHours(1));

        await world.Maintenance.ReconcileAsync(CancellationToken.None);

        Assert.Same(first, world.Store.Report);
        Assert.Equal(world.Time.GetUtcNow(), first!.RanAt);
        Assert.NotNull(first.PrunedAt);
        Assert.NotNull(first.DiskUsedGb);
    }

    [Fact]
    [Trait("requirement", "M2")]
    public async Task M2_the_job_runs_every_duty_even_when_one_fails_and_keeps_the_failure()
    {
        var world = new World();
        world.Store.Deployments.Add(new Deployment { Id = Guid.NewGuid(), EnvironmentId = Guid.NewGuid(), LogTail = "old", FinishedAt = world.Time.GetUtcNow().AddDays(-30) });
        world.Engine.ListFailure = new EngineException("Environments.Engine.Unreachable", "no list"); // an engine error: reported, the job does not fail

        await new Application.MaintenanceJob(world.Maintenance).RunAsync(default!, CancellationToken.None);

        Assert.Null(world.Store.Deployments[0].LogTail);
        Assert.Equal("no list", world.Store.Report!.EngineError);
        Assert.Equal(1, world.Engine.Pruned);
    }

    [Fact]
    [Trait("requirement", "M2")]
    public async Task M2_a_disk_the_engine_reports_without_a_size_is_a_failed_measure_and_not_a_clean_one()
    {
        var world = new World();
        world.Engine.Disks.Clear();
        world.Engine.Disks.Add(new EngineDisk("/", 0, 0));

        var report = await world.Maintenance.CleanEngineAsync(CancellationToken.None);

        Assert.Equal("The engine's server reports a disk without a size.", report.DiskError);
        Assert.Null(report.DiskTotalGb);
        Assert.Null(report.DiskPercent);
    }

    [Fact]
    [Trait("requirement", "M2")]
    public async Task M2_a_pseudo_disk_without_a_size_does_not_block_the_measure_of_the_data_disk()
    {
        var world = new World();
        world.Engine.Disks.Add(new EngineDisk("/proc", 0, 0));

        var report = await world.Maintenance.CleanEngineAsync(CancellationToken.None);

        Assert.Null(report.DiskError);
        Assert.Equal("/", report.DiskMount);
    }

    [Fact]
    [Trait("requirement", "M2")]
    public async Task M2_the_cleaning_waits_while_a_deployment_is_building_and_the_disk_is_still_measured()
    {
        var world = new World();
        world.Store.Deployments.Add(new Deployment { Id = Guid.NewGuid(), EnvironmentId = Guid.NewGuid(), State = DeploymentStates.Building, RequestedAt = world.Time.GetUtcNow() });

        var report = await world.Maintenance.CleanEngineAsync(CancellationToken.None);

        Assert.Equal(0, world.Engine.Pruned);
        Assert.Null(report.PruneError); // a deliberate wait is not a failure
        Assert.Null(report.PrunedAt);
        Assert.NotNull(report.DiskUsedGb);
    }

    [Fact]
    [Trait("requirement", "M5")]
    public async Task M5_the_disk_warning_event_is_sent_once_when_the_disk_crosses_the_line_and_again_after_it_dropped_below_or_could_not_be_read()
    {
        var world = new World();
        void SetUsed(double used)
        {
            world.Engine.Disks.Clear();
            world.Engine.Disks.Add(new EngineDisk("/", used, 100));
        }

        SetUsed(70);
        await world.Maintenance.CleanEngineAsync(CancellationToken.None);
        Assert.DoesNotContain(world.Outbox.Published, static e => e.Type == EnvironmentsEvents.EngineDiskWarning);

        SetUsed(85);
        await world.Maintenance.CleanEngineAsync(CancellationToken.None);
        var sent = Assert.Single(world.Outbox.Published, static e => e.Type == EnvironmentsEvents.EngineDiskWarning);
        Assert.Contains("85", sent.Subject, StringComparison.Ordinal); // the data carries the percent
        Assert.DoesNotContain("password", sent.Subject, StringComparison.OrdinalIgnoreCase);

        SetUsed(90); // still over: no second event
        await world.Maintenance.CleanEngineAsync(CancellationToken.None);
        Assert.Single(world.Outbox.Published, static e => e.Type == EnvironmentsEvents.EngineDiskWarning);

        // A night the disk could not be read forgets the measure (the report shows the error), so the next measure over the line is a new crossing: the event may come again after such a gap.
        world.Engine.DisksFailure = new EngineException("Environments.Engine.Unreachable", "down");
        await world.Maintenance.CleanEngineAsync(CancellationToken.None);
        world.Engine.DisksFailure = null;
        SetUsed(95);
        await world.Maintenance.CleanEngineAsync(CancellationToken.None);
        Assert.Equal(2, world.Outbox.Published.Count(static e => e.Type == EnvironmentsEvents.EngineDiskWarning));

        SetUsed(50);
        await world.Maintenance.CleanEngineAsync(CancellationToken.None);
        SetUsed(88);
        await world.Maintenance.CleanEngineAsync(CancellationToken.None);
        Assert.Equal(3, world.Outbox.Published.Count(static e => e.Type == EnvironmentsEvents.EngineDiskWarning));
    }

    [Fact]
    [Trait("requirement", "M6")]
    public async Task M6_a_failing_part_of_the_cleaning_is_announced_once_when_it_starts_to_fail()
    {
        var world = new World();
        int Sent(string part) => world.Outbox.Published.Count(e => e.Type == EnvironmentsEvents.EngineCleaningFailed && e.Subject.Contains(part, StringComparison.Ordinal));

        await world.Maintenance.CleanEngineAsync(CancellationToken.None);
        Assert.Equal(0, Sent("prune") + Sent("disk"));

        world.Engine.PruneFailure = new EngineException("Environments.Engine.PruneFailed", "docker said no");
        await world.Maintenance.CleanEngineAsync(CancellationToken.None);
        await world.Maintenance.CleanEngineAsync(CancellationToken.None); // still failing: nothing new
        Assert.Equal(1, Sent("prune"));
        Assert.Equal(0, Sent("disk"));

        world.Engine.PruneFailure = null;
        await world.Maintenance.CleanEngineAsync(CancellationToken.None);
        world.Engine.PruneFailure = new EngineException("Environments.Engine.PruneFailed", "again");
        world.Engine.DisksFailure = new EngineException("Environments.Engine.Unreachable", "down");
        await world.Maintenance.CleanEngineAsync(CancellationToken.None);
        Assert.Equal(2, Sent("prune")); // a new failure after a good run
        Assert.Equal(1, Sent("disk"));
    }
}
