using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Branchyard.Environments.Application;
using Branchyard.Environments.Domain;
using Environment = Branchyard.Environments.Domain.Environment;

namespace Branchyard.Environments.Tests;

/// <summary>A slot that follows a pull request is redeployed when the head moves; a closed pull request stops being followed (PRD L4, L5).</summary>
public sealed class EnvironmentFollowTests
{
    private const string NewHead = "eeeeeeeeeeeeeeeeeeeeeeeeeeeeeeeeeeeeeeee";

    private static async Task<(World World, Environment Environment)> RunningOnPullRequestAsync(bool? pinned = null)
    {
        var world = new World();
        world.Configuration.Max = 5;
        var (environment, _) = await world.Service.CreateAsync(
            new CreateEnvironment("Cart review", Templates.VersionId, null, [new ComponentChoice("web", Sources.OpenPullRequest, null, pinned)], null), CancellationToken.None);
        await world.Worker.RunAsync(CancellationToken.None);
        return (world, environment);
    }

    private static async Task<DeploymentSlot> WebSlotOfLastAsync(World world, Environment environment)
        => EnvironmentService.SlotsOf((await world.Store.DeploymentsAsync(environment.Id, CancellationToken.None))[0]).Single(static s => s.Component == "web");

    [Fact]
    [Trait("requirement", "L4")]
    public async Task L4_a_slot_that_follows_a_pull_request_is_redeployed_in_the_same_run_when_the_head_moves()
    {
        var (world, environment) = await RunningOnPullRequestAsync();
        world.Engine.Deployed.Clear();

        world.Sources.Move(NewHead);
        var result = await world.Worker.RunAsync(CancellationToken.None);

        var deployments = await world.Store.DeploymentsAsync(environment.Id, CancellationToken.None);
        Assert.Equal(1, result.Deployed);
        Assert.Equal(2, deployments.Count);
        Assert.Equal(DeploymentReasons.Follow, deployments[0].Reason);
        Assert.Null(deployments[0].RequestedBySubject);
        Assert.Null(deployments[0].WaitingFor);
        Assert.Equal(DeploymentStates.Succeeded, deployments[0].State);
        Assert.Equal(NewHead, (await WebSlotOfLastAsync(world, environment)).Commit);
        Assert.Single(world.Engine.Deployed);
    }

    [Fact]
    [Trait("requirement", "L4")]
    public async Task L4_an_unmoved_head_makes_no_deployment_and_a_failed_one_is_not_repeated()
    {
        var (world, environment) = await RunningOnPullRequestAsync();
        await world.Worker.RunAsync(CancellationToken.None);
        Assert.Single(await world.Store.DeploymentsAsync(environment.Id, CancellationToken.None));

        world.Sources.Move(NewHead);
        world.Engine.Outcome = new Application.Engine.EngineOutcome(false, "Environments.Engine.DeployFailed", "The build failed", null);
        await world.Worker.RunAsync(CancellationToken.None);
        await world.Worker.RunAsync(CancellationToken.None);
        await world.Worker.RunAsync(CancellationToken.None);

        Assert.Equal(2, (await world.Store.DeploymentsAsync(environment.Id, CancellationToken.None)).Count); // the head that failed is not tried again until it moves
    }

    [Fact]
    [Trait("requirement", "L4")]
    public async Task L4_a_pinned_slot_does_not_follow()
    {
        var (world, environment) = await RunningOnPullRequestAsync(pinned: true);

        world.Sources.Move(NewHead);
        await world.Worker.RunAsync(CancellationToken.None);

        Assert.Single(await world.Store.DeploymentsAsync(environment.Id, CancellationToken.None));
        Assert.True((await WebSlotOfLastAsync(world, environment)).Pinned);
    }

    [Theory]
    [InlineData("merged")]
    [InlineData("declined")]
    [Trait("requirement", "L4")]
    public async Task L4_a_pull_request_that_is_not_open_stops_being_followed_with_a_notice_and_nothing_is_undeployed(string state)
    {
        var (world, environment) = await RunningOnPullRequestAsync();
        world.Engine.Deployed.Clear();

        world.Sources.SetState(state);
        world.Sources.Move(NewHead);
        await world.Worker.RunAsync(CancellationToken.None);
        var updated = environment.UpdatedAt;
        world.Time.Advance(System.TimeSpan.FromMinutes(5));
        await world.Worker.RunAsync(CancellationToken.None);

        Assert.Equal($"web: {state}", environment.FollowNotice);
        Assert.Single(await world.Store.DeploymentsAsync(environment.Id, CancellationToken.None));
        Assert.Empty(world.Engine.Deployed);
        Assert.Empty(world.Engine.Destroyed);
        Assert.Equal(updated, environment.UpdatedAt); // the notice is written once, not on every run
    }

    [Fact]
    [Trait("requirement", "L5")]
    public async Task L5_a_stopped_environment_only_records_nothing_and_a_start_resolves_the_head_anew()
    {
        var (world, environment) = await RunningOnPullRequestAsync();
        await world.Service.StopAsync(environment, CancellationToken.None);
        await world.Worker.RunAsync(CancellationToken.None);
        world.Engine.Deployed.Clear();

        world.Sources.Move(NewHead);
        await world.Worker.RunAsync(CancellationToken.None);
        Assert.Single(await world.Store.DeploymentsAsync(environment.Id, CancellationToken.None));
        Assert.Empty(world.Engine.Deployed);

        await world.Service.StartAsync(environment, new StartEnvironment(null), CancellationToken.None);
        await world.Worker.RunAsync(CancellationToken.None);

        Assert.Equal(NewHead, (await WebSlotOfLastAsync(world, environment)).Commit);
        Assert.False((await WebSlotOfLastAsync(world, environment)).Pinned);
    }

    [Fact]
    [Trait("requirement", "L4")]
    public async Task L4_a_following_environment_that_waits_for_capacity_is_left_alone()
    {
        var world = new World();
        world.Configuration.Max = 5;
        world.Configuration.MaxRunning = 1;
        var (first, _) = await world.Service.CreateAsync(new CreateEnvironment("One", Templates.VersionId, null, null, null), CancellationToken.None);
        world.Time.Advance(System.TimeSpan.FromMinutes(1)); // the queue is ordered by the time of the request: no tie
        var (second, _) = await world.Service.CreateAsync(new CreateEnvironment("Two", Templates.VersionId, null, [new ComponentChoice("web", Sources.OpenPullRequest, null)], null), CancellationToken.None);
        await world.Worker.RunAsync(CancellationToken.None);

        world.Sources.Move(NewHead);
        await world.Worker.RunAsync(CancellationToken.None);

        Assert.Single(await world.Store.DeploymentsAsync(second.Id, CancellationToken.None)); // still the one that waits for a place
        Assert.Equal(DeploymentWaits.Capacity, (await world.Store.DeploymentsAsync(second.Id, CancellationToken.None))[0].WaitingFor);
        Assert.Equal(ObservedStates.Running, first.ObservedState);
    }

    [Fact]
    [Trait("requirement", "L4")]
    public async Task L4_a_start_after_the_pull_request_was_merged_while_stopped_keeps_the_slot_and_does_not_fail()
    {
        var (world, environment) = await RunningOnPullRequestAsync();
        var before = await WebSlotOfLastAsync(world, environment);
        await world.Service.StopAsync(environment, CancellationToken.None);
        await world.Worker.RunAsync(CancellationToken.None);
        world.Sources.SetState("merged");
        world.Sources.Move(NewHead);

        await world.Service.StartAsync(environment, new StartEnvironment(null), CancellationToken.None);
        await world.Worker.RunAsync(CancellationToken.None);

        var after = await WebSlotOfLastAsync(world, environment);
        Assert.Equal(before.Commit, after.Commit);
        Assert.Equal(DeploymentStates.Succeeded, (await world.Store.DeploymentsAsync(environment.Id, CancellationToken.None))[0].State);
    }

    [Fact]
    [Trait("requirement", "L4")]
    public async Task L4_a_start_keeps_a_pinned_slot_on_its_commit_though_the_head_moved()
    {
        var (world, environment) = await RunningOnPullRequestAsync(pinned: true);
        var before = await WebSlotOfLastAsync(world, environment);
        await world.Service.StopAsync(environment, CancellationToken.None);
        await world.Worker.RunAsync(CancellationToken.None);
        world.Sources.Move(NewHead);

        await world.Service.StartAsync(environment, new StartEnvironment(null), CancellationToken.None);
        await world.Worker.RunAsync(CancellationToken.None);

        Assert.Equal(before.Commit, (await WebSlotOfLastAsync(world, environment)).Commit);
    }
}
