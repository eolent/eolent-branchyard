using System.Linq;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using Branchyard.Environments.Application;
using Branchyard.Environments.Application.Engine;
using Branchyard.Environments.Domain;
using Environment = Branchyard.Environments.Domain.Environment;

namespace Branchyard.Environments.Tests;

/// <summary>The report on what the engine has and Branchyard records (PRD M1): it reports, it never deletes.</summary>
public sealed class EnvironmentReconcileTests
{
    private static async Task<(World World, Environment Environment, EngineInventory Matching)> RunningAsync()
    {
        var world = new World();
        world.Configuration.Max = 5;
        var (environment, _) = await world.Service.CreateAsync(new CreateEnvironment("Cart review", Templates.VersionId, null, null), CancellationToken.None);
        await world.Worker.RunAsync(CancellationToken.None);
        var clones = world.Engine.Deployed[0].Clones.Select(static c => c.Name).ToList();
        var matching = new EngineInventory([environment.EngineStackName], clones);
        world.Engine.Inventory = matching;
        return (world, environment, matching);
    }

    private static readonly JsonSerializerOptions Web = new(JsonSerializerDefaults.Web);

    private static ReportItem[] Items(string json) => JsonSerializer.Deserialize<ReportItem[]>(json, Web) ?? [];

    [Fact]
    [Trait("requirement", "M1")]
    public async Task M1_an_engine_that_matches_the_records_gives_an_empty_report()
    {
        var (world, _, _) = await RunningAsync();

        var report = await world.Maintenance.ReconcileAsync(CancellationToken.None);

        Assert.Null(report.EngineError);
        Assert.Empty(Items(report.OnlyInEngineJson));
        Assert.Empty(Items(report.OnlyInRecordsJson));
        Assert.Equal(world.Time.GetUtcNow(), report.RanAt);
    }

    [Fact]
    [Trait("requirement", "M1")]
    public async Task M1_a_stack_and_a_clone_the_engine_has_without_a_record_are_reported_and_nothing_is_deleted()
    {
        var (world, environment, matching) = await RunningAsync();
        world.Engine.Inventory = new EngineInventory([.. matching.Stacks, "by-ghost"], [.. matching.Clones, "by-ghost-api"]);

        var report = await world.Maintenance.ReconcileAsync(CancellationToken.None);

        Assert.Equal([new ReportItem("stack", "by-ghost", null), new ReportItem("clone", "by-ghost-api", null)], Items(report.OnlyInEngineJson));
        Assert.Empty(Items(report.OnlyInRecordsJson));
        Assert.Empty(world.Engine.Destroyed);
        Assert.Equal(WantedStates.Running, environment.WantedState);
    }

    [Fact]
    [Trait("requirement", "M1")]
    public async Task M1_a_deployed_environment_the_engine_lacks_is_reported_with_its_stack_and_clones()
    {
        var (world, environment, matching) = await RunningAsync();
        world.Engine.Inventory = new EngineInventory([], []);

        var report = await world.Maintenance.ReconcileAsync(CancellationToken.None);

        var items = Items(report.OnlyInRecordsJson);
        Assert.Contains(new ReportItem("stack", environment.EngineStackName, environment.Id), items);
        Assert.All(matching.Clones, name => Assert.Contains(new ReportItem("clone", name, environment.Id), items));
        Assert.Empty(Items(report.OnlyInEngineJson));
    }

    [Fact]
    [Trait("requirement", "M1")]
    public async Task M1_an_environment_that_was_never_deployed_or_is_destroyed_is_not_reported_missing_and_its_names_are_known_until_removed()
    {
        var world = new World();
        world.Configuration.Max = 5;
        var (queued, _) = await world.Service.CreateAsync(new CreateEnvironment("Cart review", Templates.VersionId, null, null), CancellationToken.None);
        world.Engine.Inventory = new EngineInventory([], []);

        var report = await world.Maintenance.ReconcileAsync(CancellationToken.None);
        Assert.Empty(Items(report.OnlyInRecordsJson)); // queued: nothing deployed yet

        // Wanted destroyed but not yet removed: its stack is still its own, not an orphan.
        queued.WantedState = WantedStates.Destroyed;
        world.Engine.Inventory = new EngineInventory([queued.EngineStackName], []);
        report = await world.Maintenance.ReconcileAsync(CancellationToken.None);
        Assert.Empty(Items(report.OnlyInEngineJson));
        Assert.Empty(Items(report.OnlyInRecordsJson));
    }

    [Fact]
    [Trait("requirement", "M1")]
    public async Task M1_an_engine_that_cannot_be_read_is_reported_with_the_reason_and_the_last_lists_are_replaced()
    {
        var (world, _, matching) = await RunningAsync();
        world.Engine.Inventory = new EngineInventory([.. matching.Stacks, "by-ghost"], matching.Clones);
        await world.Maintenance.ReconcileAsync(CancellationToken.None);

        world.Engine.ListFailure = new EngineException("Environments.Engine.Unreachable", "Komodo did not answer");
        var report = await world.Maintenance.ReconcileAsync(CancellationToken.None);

        Assert.Equal("Komodo did not answer", report.EngineError);
        Assert.Empty(Items(report.OnlyInEngineJson));
        Assert.Same(report, await world.Store.EngineReportAsync(CancellationToken.None)); // one row for the tenant, replaced by each run
    }

    [Fact]
    [Trait("requirement", "M1")]
    public async Task M1_an_environment_removed_while_the_engine_was_listed_is_not_reported_as_an_orphan()
    {
        var (world, environment, matching) = await RunningAsync();
        world.Engine.OnList = () =>
        {
            // The worker removed the stack after the listing was taken and marked the environment destroyed before the records were read again.
            environment.WantedState = WantedStates.Destroyed;
            environment.ObservedState = ObservedStates.Destroyed;
            environment.DestroyedAt = world.Time.GetUtcNow();
        };

        var report = await world.Maintenance.ReconcileAsync(CancellationToken.None);

        Assert.Empty(Items(report.OnlyInEngineJson));
        Assert.Equal(matching.Stacks, world.Engine.Inventory.Stacks);
    }

    [Fact]
    [Trait("requirement", "M1")]
    public async Task M1_an_environment_that_finished_deploying_or_was_removed_during_the_listing_is_not_reported_missing()
    {
        var (world, environment, _) = await RunningAsync();
        world.Engine.Inventory = new EngineInventory([], []);
        environment.ObservedState = ObservedStates.Creating; // still deploying when the records are read first
        world.Engine.OnList = () => environment.ObservedState = ObservedStates.Running; // done before they are read again

        var report = await world.Maintenance.ReconcileAsync(CancellationToken.None);
        Assert.Empty(Items(report.OnlyInRecordsJson));

        environment.ObservedState = ObservedStates.Running;
        world.Engine.OnList = () =>
        {
            environment.WantedState = WantedStates.Destroyed;
            environment.ObservedState = ObservedStates.Destroyed;
            environment.DestroyedAt = world.Time.GetUtcNow();
        };
        report = await world.Maintenance.ReconcileAsync(CancellationToken.None);
        Assert.Empty(Items(report.OnlyInRecordsJson));
    }

    [Fact]
    [Trait("requirement", "M6")]
    public async Task M6_differences_are_announced_once_when_they_appear_and_again_after_they_went_away()
    {
        var (world, _, matching) = await RunningAsync();
        int Sent() => world.Outbox.Published.Count(static e => e.Type == EnvironmentsEvents.EngineDifferences);

        await world.Maintenance.ReconcileAsync(CancellationToken.None);
        Assert.Equal(0, Sent());

        world.Engine.Inventory = new EngineInventory([.. matching.Stacks, "by-ghost"], matching.Clones);
        await world.Maintenance.ReconcileAsync(CancellationToken.None);
        await world.Maintenance.ReconcileAsync(CancellationToken.None); // the same differences: nothing new
        Assert.Equal(1, Sent());

        world.Engine.Inventory = matching;
        await world.Maintenance.ReconcileAsync(CancellationToken.None);
        world.Engine.Inventory = new EngineInventory([.. matching.Stacks, "by-ghost"], matching.Clones);
        await world.Maintenance.ReconcileAsync(CancellationToken.None);
        Assert.Equal(2, Sent());
    }
}
