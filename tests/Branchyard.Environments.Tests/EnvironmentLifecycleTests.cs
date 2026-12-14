using System;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Branchyard.Environments.Application;
using Branchyard.Environments.Domain;
using Eolent.Kernel.Authorization;
using Eolent.Kernel.Errors;
using Environment = Branchyard.Environments.Domain.Environment;

namespace Branchyard.Environments.Tests;

/// <summary>Stop and start of an environment, the place of the running limit, and the system's stop of a failed first deployment (PRD E4, E6, D3, D7; ERD section 5).</summary>
public sealed class EnvironmentLifecycleTests
{
    private static async Task<string> CodeOf(Func<Task> action) => (await Assert.ThrowsAsync<EolentException>(action)).Code;

    private static async Task<(World World, Environment Environment)> RunningAsync(int maxRunning = 1)
    {
        var world = new World();
        world.Configuration.Max = 5;
        world.Configuration.MaxRunning = maxRunning;
        var (environment, _) = await world.Service.CreateAsync(new CreateEnvironment("Cart review", Templates.VersionId, null, null), CancellationToken.None);
        await world.Worker.RunAsync(CancellationToken.None);
        return (world, environment);
    }

    private static Task<(Environment Environment, Deployment Deployment)> CreateSecondAsync(World world)
        => world.Service.CreateAsync(new CreateEnvironment("Second", Templates.VersionId, null, null), CancellationToken.None);

    [Fact]
    [Trait("requirement", "E6")]
    public async Task E6_stop_is_wanted_at_once_and_the_worker_stops_the_containers_and_confirms()
    {
        var (world, environment) = await RunningAsync();

        await world.Service.StopAsync(environment, CancellationToken.None);

        Assert.Equal(WantedStates.Stopped, environment.WantedState);
        Assert.NotNull(environment.StoppedAt);
        Assert.Equal(ObservedStates.Running, environment.ObservedState);
        var result = await world.Worker.RunAsync(CancellationToken.None);

        Assert.Equal(1, result.Stopped);
        Assert.Equal("by-shopa", Assert.Single(world.Engine.Stopped));
        Assert.Equal(ObservedStates.Stopped, environment.ObservedState);
        Assert.Empty(world.Engine.Destroyed);
        Assert.Null(environment.DestroyedAt);
    }

    [Fact]
    [Trait("requirement", "E6")]
    public async Task E6_stop_cancels_a_waiting_deployment_and_repeating_it_changes_nothing()
    {
        var (world, environment) = await RunningAsync();
        var waiting = await world.Service.RedeployAsync(environment, new RedeployEnvironment(null), CancellationToken.None);

        await world.Service.StopAsync(environment, CancellationToken.None);
        var stoppedAt = environment.StoppedAt;
        await world.Service.StopAsync(environment, CancellationToken.None);

        Assert.Equal(DeploymentStates.Cancelled, waiting.State);
        Assert.Equal(stoppedAt, environment.StoppedAt);
        await world.Worker.RunAsync(CancellationToken.None);
        Assert.Single(world.Engine.Deployed);
    }

    [Fact]
    [Trait("requirement", "E6")]
    public async Task E6_a_stopped_environment_keeps_its_database_and_its_host_name()
    {
        var world = new World();
        world.Templates.Definition = ComposeRendererTests.WithDatabase();
        var (environment, _) = await world.Service.CreateAsync(new CreateEnvironment("Cart review", Templates.VersionId, null, null), CancellationToken.None);
        await world.Worker.RunAsync(CancellationToken.None);

        await world.Service.StopAsync(environment, CancellationToken.None);
        await world.Worker.RunAsync(CancellationToken.None);

        Assert.Empty(world.Database.Dropped);
        Assert.Equal("shopa", environment.HostName);
        Assert.Equal("shop_shopa", environment.DatabaseName);
        Assert.NotNull(environment.ProtectedSecret);
    }

    [Fact]
    [Trait("requirement", "E6")]
    public async Task E6_a_destroyed_environment_cannot_be_stopped_or_started()
    {
        var (world, environment) = await RunningAsync();
        await world.Service.DestroyAsync(environment, CancellationToken.None);

        Assert.Equal("Environments.Environments.Destroyed", await CodeOf(() => world.Service.StopAsync(environment, CancellationToken.None)));
        Assert.Equal("Environments.Environments.Destroyed", await CodeOf(() => world.Service.StartAsync(environment, new StartEnvironment(null), CancellationToken.None)));
    }

    [Fact]
    [Trait("requirement", "D7")]
    public async Task D7_a_stopping_environment_keeps_its_place_until_the_engine_confirms()
    {
        var (world, environment) = await RunningAsync();
        await world.Service.StopAsync(environment, CancellationToken.None);

        Assert.True(environment.HoldsPlace);
        Assert.Equal("Environments.Environments.NoPlace", await CodeOf(() => CreateSecondAsync(world)));

        await world.Worker.RunAsync(CancellationToken.None);

        Assert.False(environment.HoldsPlace);
        var (second, _) = await CreateSecondAsync(world);
        Assert.Equal(WantedStates.Running, second.WantedState);
    }

    [Fact]
    [Trait("requirement", "D7")]
    public async Task D7_a_place_is_never_granted_by_the_observed_state_alone()
    {
        var (world, environment) = await RunningAsync();
        await world.Service.StopAsync(environment, CancellationToken.None);
        world.Engine.StopFailure = new Application.Engine.EngineException("Environments.Engine.StopFailed", "The containers could not be stopped: timeout");

        var result = await world.Worker.RunAsync(CancellationToken.None);

        Assert.Equal(0, result.Stopped);
        Assert.True(environment.HoldsPlace);
        Assert.Contains("timeout", environment.ObservationNote, StringComparison.Ordinal);
        Assert.Equal("Environments.Environments.NoPlace", await CodeOf(() => CreateSecondAsync(world)));

        world.Engine.StopFailure = null;
        await world.Worker.RunAsync(CancellationToken.None);
        Assert.Equal(ObservedStates.Stopped, environment.ObservedState);
        Assert.Null(environment.ObservationNote);
    }

    [Fact]
    [Trait("requirement", "E6")]
    public async Task E6_start_queues_a_deployment_with_the_last_refs_and_the_worker_brings_it_back()
    {
        var (world, environment) = await RunningAsync();
        await world.Service.StopAsync(environment, CancellationToken.None);
        await world.Worker.RunAsync(CancellationToken.None);
        world.Engine.Deployed.Clear();

        var start = await world.Service.StartAsync(environment, new StartEnvironment(null), CancellationToken.None);

        Assert.Equal(DeploymentReasons.Start, start.Reason);
        Assert.Equal(2, start.Sequence);
        Assert.Equal(WantedStates.Running, environment.WantedState);
        Assert.Null(environment.StoppedAt);
        var result = await world.Worker.RunAsync(CancellationToken.None);

        Assert.Equal(1, result.Deployed);
        Assert.Equal(DeploymentStates.Succeeded, start.State);
        Assert.Equal(ObservedStates.Running, environment.ObservedState);
        Assert.Single(world.Engine.Deployed);
    }

    [Fact]
    [Trait("requirement", "L5")]
    public async Task L5_start_can_change_a_slot_and_only_the_start_uses_the_new_ref()
    {
        var (world, environment) = await RunningAsync();
        await world.Service.StopAsync(environment, CancellationToken.None);
        await world.Worker.RunAsync(CancellationToken.None);

        var start = await world.Service.StartAsync(environment, new StartEnvironment([new ComponentChoice("web", Sources.OpenPullRequest, null)]), CancellationToken.None);

        var web = EnvironmentService.SlotsOf(start).Single(static s => s.Component == "web");
        Assert.Equal(RefKinds.PullRequest, web.RefKind);
        Assert.Equal(Sources.OpenPullRequest, web.PullRequestId);
        Assert.All(EnvironmentService.SlotsOf(start).Where(static s => s.Component != "web"), static s => Assert.NotEqual(RefKinds.PullRequest, s.RefKind));
    }

    [Fact]
    [Trait("requirement", "D7")]
    public async Task D7_start_is_refused_while_another_environment_holds_the_only_place_and_works_when_it_stops()
    {
        var (world, first) = await RunningAsync();
        await world.Service.StopAsync(first, CancellationToken.None);
        await world.Worker.RunAsync(CancellationToken.None);
        var (second, _) = await CreateSecondAsync(world);
        await world.Worker.RunAsync(CancellationToken.None);

        Assert.Equal("Environments.Environments.NoPlace", await CodeOf(() => world.Service.StartAsync(first, new StartEnvironment(null), CancellationToken.None)));
        Assert.Equal(WantedStates.Stopped, first.WantedState);

        await world.Service.StopAsync(second, CancellationToken.None);
        await world.Worker.RunAsync(CancellationToken.None);
        await world.Service.StartAsync(first, new StartEnvironment(null), CancellationToken.None);

        Assert.Equal(WantedStates.Running, first.WantedState);
    }

    [Fact]
    [Trait("requirement", "E6")]
    public async Task E6_start_of_a_running_environment_is_refused_and_so_is_a_redeploy_of_a_stopped_one()
    {
        var (world, environment) = await RunningAsync();

        Assert.Equal("Environments.Environments.NotStopped", await CodeOf(() => world.Service.StartAsync(environment, new StartEnvironment(null), CancellationToken.None)));

        await world.Service.StopAsync(environment, CancellationToken.None);
        Assert.Equal("Environments.Environments.Stopped", await CodeOf(() => world.Service.RedeployAsync(environment, new RedeployEnvironment(null), CancellationToken.None)));
    }

    [Fact]
    [Trait("requirement", "E3")]
    public async Task E3_only_the_owner_or_a_holder_of_the_any_right_may_stop_or_start()
    {
        var (world, environment) = await RunningAsync();
        world.Callers.Current = new Caller(PrincipalKind.User, Callers.Other, null, null);

        Assert.Equal("Eolent.Forbidden", await CodeOf(() => world.Service.StopAsync(environment, CancellationToken.None)));

        world.Permissions.Held.Add("Environments.Environments.ChangeAny");
        await world.Service.StopAsync(environment, CancellationToken.None);
        Assert.Equal(WantedStates.Stopped, environment.WantedState);
    }

    [Fact]
    [Trait("requirement", "D7")]
    public async Task D7_a_state_the_engine_does_not_know_is_stopped_and_not_taken_for_stopped()
    {
        var (world, environment) = await RunningAsync();
        await world.Service.StopAsync(environment, CancellationToken.None);
        world.Engine.State = ObservedStates.Unknown;
        world.Engine.StopFailure = new Application.Engine.EngineException("Environments.Engine.StopFailed", "timeout");

        await world.Worker.RunAsync(CancellationToken.None);

        Assert.True(environment.HoldsPlace);
        Assert.NotEqual(ObservedStates.Stopped, environment.ObservedState);

        world.Engine.StopFailure = null;
        await world.Worker.RunAsync(CancellationToken.None);

        Assert.Single(world.Engine.Stopped);
        Assert.False(environment.HoldsPlace);
    }

    [Fact]
    [Trait("requirement", "E6")]
    public async Task E6_a_stop_asked_in_the_middle_of_a_build_is_carried_out_by_the_next_run()
    {
        var world = new World();
        world.Configuration.Max = 5;
        var (environment, _) = await world.Service.CreateAsync(new CreateEnvironment("Cart review", Templates.VersionId, null, null), CancellationToken.None);
        world.Engine.DuringDeploy = () => world.Service.StopAsync(environment, CancellationToken.None);

        await world.Worker.RunAsync(CancellationToken.None);

        // The build had started: its containers run, honestly reported, and the place is still held.
        Assert.Equal(WantedStates.Stopped, environment.WantedState);
        Assert.Equal(ObservedStates.Running, environment.ObservedState);
        Assert.True(environment.HoldsPlace);

        world.Engine.DuringDeploy = null;
        await world.Worker.RunAsync(CancellationToken.None);

        Assert.Equal(ObservedStates.Stopped, environment.ObservedState);
        Assert.False(environment.HoldsPlace);
        Assert.Single(world.Engine.Stopped);
    }

    [Fact]
    [Trait("requirement", "E4")]
    public async Task E4_a_stopped_environment_that_the_engine_confirms_stopped_is_not_written_again_every_run()
    {
        var (world, environment) = await RunningAsync();
        await world.Service.StopAsync(environment, CancellationToken.None);
        await world.Worker.RunAsync(CancellationToken.None);
        var (updatedAt, observedAt) = (environment.UpdatedAt, environment.ObservedAt);
        world.Time.Advance(TimeSpan.FromMinutes(5));
        var commits = world.Unit.Commits;

        await world.Worker.RunAsync(CancellationToken.None);

        Assert.Equal(updatedAt, environment.UpdatedAt);
        Assert.Equal(observedAt, environment.ObservedAt);
        Assert.Equal(ObservedStates.Stopped, environment.ObservedState);
        Assert.True(world.Unit.Commits - commits <= 3, "only the steps that always commit (the interrupted-build cleanup, the expiry step), not one per idle environment");
    }

    [Fact]
    [Trait("requirement", "E4")]
    public async Task E4_what_is_wanted_stopped_is_stopped_again_when_the_engine_runs_it()
    {
        var (world, environment) = await RunningAsync();
        await world.Service.StopAsync(environment, CancellationToken.None);
        await world.Worker.RunAsync(CancellationToken.None);
        world.Engine.Stopped.Clear();
        world.Engine.State = ObservedStates.Running; // the server restarted and the containers came back

        var result = await world.Worker.RunAsync(CancellationToken.None);

        Assert.Equal(1, result.Stopped);
        Assert.Single(world.Engine.Stopped);
        Assert.Equal(ObservedStates.Stopped, environment.ObservedState);
    }

    [Fact]
    [Trait("requirement", "D3")]
    public async Task D3_when_the_first_deployment_fails_the_system_stops_the_environment_and_frees_the_place()
    {
        var world = new World();
        world.Configuration.Max = 5;
        world.Configuration.MaxRunning = 1;
        world.Engine.Outcome = new Application.Engine.EngineOutcome(false, "Environments.Engine.DeployFailed", "The build failed", null);
        var (environment, deployment) = await world.Service.CreateAsync(new CreateEnvironment("Cart review", Templates.VersionId, null, null), CancellationToken.None);

        await world.Worker.RunAsync(CancellationToken.None);

        Assert.Equal(DeploymentStates.Failed, deployment.State);
        Assert.Equal(WantedStates.Stopped, environment.WantedState);
        Assert.NotNull(environment.StoppedAt);
        Assert.True(environment.HoldsPlace, "until the engine confirms the stop");
        await world.Worker.RunAsync(CancellationToken.None);
        Assert.Equal(ObservedStates.Stopped, environment.ObservedState);
        Assert.False(environment.HoldsPlace);
        Assert.Equal("The build failed", deployment.FailureSummary);
        var (second, _) = await CreateSecondAsync(world);
        Assert.Equal(WantedStates.Running, second.WantedState);
    }

    [Fact]
    [Trait("requirement", "D3")]
    public async Task D3_a_failed_later_deployment_does_not_stop_the_environment()
    {
        var (world, environment) = await RunningAsync();
        world.Engine.Outcome = new Application.Engine.EngineOutcome(false, "Environments.Engine.DeployFailed", "The build failed", null);
        await world.Service.RedeployAsync(environment, new RedeployEnvironment(null), CancellationToken.None);

        await world.Worker.RunAsync(CancellationToken.None);

        Assert.Equal(WantedStates.Running, environment.WantedState);
        Assert.Equal(ObservedStates.Failed, environment.ObservedState);
    }

    [Fact]
    [Trait("requirement", "E6")]
    public async Task E6_a_stopped_environment_still_counts_for_the_most_environments_but_not_for_the_running_limit()
    {
        var (world, environment) = await RunningAsync();
        world.Configuration.Max = 1;
        await world.Service.StopAsync(environment, CancellationToken.None);
        await world.Worker.RunAsync(CancellationToken.None);

        Assert.Equal("Environments.Environments.LimitReached", await CodeOf(() => CreateSecondAsync(world)));
    }
}
