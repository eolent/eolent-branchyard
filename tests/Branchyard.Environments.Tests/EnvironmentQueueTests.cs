using System;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Branchyard.Environments.Application;
using Branchyard.Environments.Application.Engine;
using Branchyard.Environments.Domain;
using Eolent.Kernel.Errors;
using Environment = Branchyard.Environments.Domain.Environment;

namespace Branchyard.Environments.Tests;

/// <summary>The queue for capacity (PRD D7, D1, X2; ERD section 5): a create or a start joins it, and only the worker grants a place.</summary>
public sealed class EnvironmentQueueTests
{
    private static World OnePlace()
    {
        var world = new World();
        world.Configuration.Max = 5;
        world.Configuration.MaxRunning = 1;
        world.Templates.Pool.Add("shopc");
        return world;
    }

    private static async Task<(Environment Environment, Deployment Deployment)> CreateAsync(World world, string name)
        => await world.Service.CreateAsync(new CreateEnvironment(name, Templates.VersionId, null, null), CancellationToken.None);

    [Fact]
    [Trait("requirement", "D7")]
    public async Task D7_a_create_joins_the_queue_and_the_worker_grants_the_place_and_deploys_it()
    {
        var world = OnePlace();

        var (environment, deployment) = await CreateAsync(world, "First");

        Assert.Equal(DeploymentWaits.Capacity, deployment.WaitingFor);
        Assert.DoesNotContain(environment, Places.Holders([environment], new[] { environment.Id }.ToHashSet()));
        var result = await world.Worker.RunAsync(CancellationToken.None);

        Assert.Equal(1, result.Deployed);
        Assert.Null(deployment.WaitingFor);
        Assert.Equal(DeploymentStates.Succeeded, deployment.State);
    }

    [Fact]
    [Trait("requirement", "D7")]
    public async Task D7_X2_two_creates_for_the_last_place_are_never_both_granted_and_the_older_one_goes_first()
    {
        var world = OnePlace();
        var (first, firstDeployment) = await CreateAsync(world, "First");
        world.Time.Advance(TimeSpan.FromMinutes(1));
        var (second, secondDeployment) = await CreateAsync(world, "Second");

        var result = await world.Worker.RunAsync(CancellationToken.None);

        Assert.Equal(1, result.Deployed);
        Assert.Equal(DeploymentStates.Succeeded, firstDeployment.State);
        Assert.Equal(DeploymentStates.Queued, secondDeployment.State);
        Assert.Equal(DeploymentWaits.Capacity, secondDeployment.WaitingFor);
        Assert.Single(world.Engine.Deployed);
        Assert.Equal(1, (await world.Service.QueuePositionsAsync(CancellationToken.None))[second.Id]);
        Assert.DoesNotContain(first.Id, (await world.Service.QueuePositionsAsync(CancellationToken.None)).Keys);

        // The run again changes nothing while the place is taken.
        await world.Worker.RunAsync(CancellationToken.None);
        Assert.Single(world.Engine.Deployed);
    }

    [Fact]
    [Trait("requirement", "D7")]
    public async Task D7_the_waiting_one_is_deployed_in_the_same_run_that_confirms_the_stop_of_the_one_before()
    {
        var world = OnePlace();
        var (first, _) = await CreateAsync(world, "First");
        await world.Worker.RunAsync(CancellationToken.None);
        var (second, secondDeployment) = await CreateAsync(world, "Second");
        await world.Worker.RunAsync(CancellationToken.None);
        Assert.Equal(DeploymentStates.Queued, secondDeployment.State);

        await world.Service.StopAsync(first, CancellationToken.None);
        var result = await world.Worker.RunAsync(CancellationToken.None);

        Assert.Equal(1, result.Stopped);
        Assert.Equal(DeploymentStates.Succeeded, secondDeployment.State);
        Assert.Equal(["engine.deploy", "engine.stop", "engine.deploy"], world.Database.Calls);
        Assert.Equal(ObservedStates.Running, second.ObservedState);
    }

    [Fact]
    [Trait("requirement", "D7")]
    public async Task D7_a_place_is_not_granted_while_the_engine_has_not_confirmed_the_stop_of_its_holder()
    {
        var world = OnePlace();
        var (first, _) = await CreateAsync(world, "First");
        await world.Worker.RunAsync(CancellationToken.None);
        var (_, secondDeployment) = await CreateAsync(world, "Second");
        await world.Service.StopAsync(first, CancellationToken.None);
        world.Engine.StopFailure = new EngineException("Environments.Engine.StopFailed", "timeout");

        await world.Worker.RunAsync(CancellationToken.None);

        Assert.True(first.HoldsPlace);
        Assert.Equal(DeploymentWaits.Capacity, secondDeployment.WaitingFor);
        Assert.Single(world.Engine.Deployed);

        world.Engine.StopFailure = null;
        await world.Worker.RunAsync(CancellationToken.None);

        Assert.Equal(DeploymentStates.Succeeded, secondDeployment.State);
    }

    [Fact]
    [Trait("requirement", "D7")]
    public async Task D7_starts_of_two_stopped_environments_for_the_one_free_place_run_one_at_a_time_in_the_order_of_the_requests()
    {
        var world = OnePlace();
        var (a, _) = await CreateAsync(world, "A");
        await world.Worker.RunAsync(CancellationToken.None);
        await world.Service.StopAsync(a, CancellationToken.None);
        await world.Worker.RunAsync(CancellationToken.None);
        var (b, _) = await CreateAsync(world, "B");
        await world.Worker.RunAsync(CancellationToken.None);
        await world.Service.StopAsync(b, CancellationToken.None);
        await world.Worker.RunAsync(CancellationToken.None);
        world.Engine.Deployed.Clear();

        world.Time.Advance(TimeSpan.FromMinutes(1));
        var startB = await world.Service.StartAsync(b, new StartEnvironment(null), CancellationToken.None);
        world.Time.Advance(TimeSpan.FromMinutes(1));
        var startA = await world.Service.StartAsync(a, new StartEnvironment(null), CancellationToken.None);
        Assert.Equal(DeploymentWaits.Capacity, startA.WaitingFor);

        await world.Worker.RunAsync(CancellationToken.None);

        Assert.Equal(DeploymentStates.Succeeded, startB.State);
        Assert.Equal(DeploymentStates.Queued, startA.State);
        Assert.Equal(1, (await world.Service.QueuePositionsAsync(CancellationToken.None))[a.Id]);
        Assert.Single(world.Engine.Deployed);
    }

    [Fact]
    [Trait("requirement", "D7")]
    public async Task D7_a_stop_taken_back_by_a_start_before_the_worker_ran_keeps_its_place_and_no_second_one_is_granted()
    {
        var world = OnePlace();
        var (a, _) = await CreateAsync(world, "A");
        await world.Worker.RunAsync(CancellationToken.None);
        Assert.Equal(ObservedStates.Running, a.ObservedState);

        await world.Service.StopAsync(a, CancellationToken.None);
        world.Time.Advance(TimeSpan.FromMinutes(1));
        var startA = await world.Service.StartAsync(a, new StartEnvironment(null), CancellationToken.None);
        world.Time.Advance(TimeSpan.FromMinutes(1));
        var (b, createB) = await CreateAsync(world, "B");
        world.Engine.Deployed.Clear();

        await world.Worker.RunAsync(CancellationToken.None);

        // A's containers never stopped: it keeps the only place and is deployed again; B must wait.
        Assert.Equal(DeploymentStates.Succeeded, startA.State);
        Assert.Equal(DeploymentStates.Queued, createB.State);
        Assert.Equal(DeploymentWaits.Capacity, createB.WaitingFor);
        Assert.Single(world.Engine.Deployed);
        Assert.Equal(1, (await world.Service.QueuePositionsAsync(CancellationToken.None))[b.Id]);
    }

    [Fact]
    [Trait("requirement", "D1")]
    public async Task D1_a_request_that_waits_for_capacity_is_not_replaced_and_a_redeploy_behind_it_is_refused()
    {
        var world = OnePlace();
        await CreateAsync(world, "First");
        await world.Worker.RunAsync(CancellationToken.None);
        var (second, waiting) = await CreateAsync(world, "Second");

        var code = (await Assert.ThrowsAsync<EolentException>(() => world.Service.RedeployAsync(second, new RedeployEnvironment(null), CancellationToken.None))).Code;

        Assert.Equal("Environments.Environments.DeploymentWaiting", code);
        Assert.Equal(DeploymentStates.Queued, waiting.State);
        Assert.Equal(DeploymentWaits.Capacity, waiting.WaitingFor);
    }

    [Fact]
    [Trait("requirement", "D7")]
    public async Task D7_stopping_or_destroying_one_that_waits_cancels_its_request_and_takes_it_out_of_the_queue()
    {
        var world = OnePlace();
        await CreateAsync(world, "First");
        await world.Worker.RunAsync(CancellationToken.None);
        var (second, secondDeployment) = await CreateAsync(world, "Second");
        var (third, thirdDeployment) = await CreateAsync(world, "Third");

        await world.Service.StopAsync(second, CancellationToken.None);
        await world.Service.DestroyAsync(third, CancellationToken.None);

        Assert.Equal(DeploymentStates.Cancelled, secondDeployment.State);
        Assert.Equal(DeploymentStates.Cancelled, thirdDeployment.State);
        Assert.Null(secondDeployment.WaitingFor);
        Assert.Null(thirdDeployment.WaitingFor);
        Assert.Empty(await world.Service.QueuePositionsAsync(CancellationToken.None));
    }

    [Fact]
    [Trait("requirement", "D7")]
    public async Task D7_a_request_of_an_environment_that_is_no_longer_wanted_running_is_cancelled_by_the_worker()
    {
        var world = OnePlace();
        await CreateAsync(world, "First");
        await world.Worker.RunAsync(CancellationToken.None);
        var (second, waiting) = await CreateAsync(world, "Second");
        second.WantedState = WantedStates.Stopped; // changed behind the request's back (for example by the expiry)

        await world.Worker.RunAsync(CancellationToken.None);

        Assert.Equal(DeploymentStates.Cancelled, waiting.State);
        Assert.Null(waiting.WaitingFor);
    }

    [Fact]
    [Trait("requirement", "D7")]
    public async Task D7_with_more_places_more_are_granted_in_one_run()
    {
        var world = OnePlace();
        world.Configuration.MaxRunning = 2;
        await CreateAsync(world, "First");
        await CreateAsync(world, "Second");
        await CreateAsync(world, "Third");

        var result = await world.Worker.RunAsync(CancellationToken.None);

        Assert.Equal(2, result.Deployed);
        Assert.Single((await world.Service.QueuePositionsAsync(CancellationToken.None)));
    }
}
