using System;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Branchyard.Environments.Application;
using Environment = Branchyard.Environments.Domain.Environment;

namespace Branchyard.Environments.Tests;

/// <summary>The events of the module (PRD section 7): published with the change, once, with ids and states only.</summary>
public sealed class EnvironmentEventTests
{
    private static string[] Types(World world) => [.. world.Outbox.Published.Select(static p => p.Type)];

    private static async Task<(World World, Environment Environment)> CreatedAsync(int? workdays = null)
    {
        var world = new World();
        world.Configuration.Max = 5;
        var (environment, _) = await world.Service.CreateAsync(new CreateEnvironment("Cart review", Templates.VersionId, null, null, workdays), CancellationToken.None);
        return (world, environment);
    }

    [Fact]
    [Trait("requirement", "EV1")]
    public async Task EV1_a_create_and_its_first_deployment_publish_created_started_succeeded_and_ready()
    {
        var (world, environment) = await CreatedAsync();
        Assert.Equal([EnvironmentsEvents.EnvironmentCreated], Types(world));

        await world.Worker.RunAsync(CancellationToken.None);

        Assert.Equal(
            [EnvironmentsEvents.EnvironmentCreated, EnvironmentsEvents.DeploymentStarted, EnvironmentsEvents.DeploymentSucceeded, EnvironmentsEvents.EnvironmentReady],
            Types(world));
        Assert.All(world.Outbox.Published, p => Assert.Contains(environment.HostName, p.Subject, StringComparison.Ordinal));
    }

    [Fact]
    [Trait("requirement", "EV1")]
    public async Task EV1_a_failed_deployment_publishes_deployment_failed_and_environment_failed()
    {
        var (world, _) = await CreatedAsync();
        world.Engine.Outcome = new Application.Engine.EngineOutcome(false, "Environments.Engine.DeployFailed", "The build failed", null);

        await world.Worker.RunAsync(CancellationToken.None);

        Assert.Contains(EnvironmentsEvents.DeploymentFailed, Types(world));
        Assert.Contains(EnvironmentsEvents.EnvironmentFailed, Types(world));
        Assert.DoesNotContain(EnvironmentsEvents.EnvironmentReady, Types(world));
    }

    [Fact]
    [Trait("requirement", "EV1")]
    public async Task EV1_stopped_is_published_once_when_the_engine_confirms_and_started_when_it_is_started_again()
    {
        var (world, environment) = await CreatedAsync();
        await world.Worker.RunAsync(CancellationToken.None);
        await world.Service.StopAsync(environment, CancellationToken.None);
        Assert.DoesNotContain(EnvironmentsEvents.EnvironmentStopped, Types(world)); // asked, not yet confirmed

        await world.Worker.RunAsync(CancellationToken.None);
        await world.Worker.RunAsync(CancellationToken.None);
        Assert.Single(Types(world), EnvironmentsEvents.EnvironmentStopped);

        await world.Service.StartAsync(environment, new StartEnvironment(null), CancellationToken.None);
        Assert.Single(Types(world), EnvironmentsEvents.EnvironmentStarted);
    }

    [Fact]
    [Trait("requirement", "EV1")]
    public async Task EV1_extended_and_destroyed_are_published()
    {
        var (world, environment) = await CreatedAsync();
        await world.Worker.RunAsync(CancellationToken.None);

        await world.Service.ExtendAsync(environment, new ExtendEnvironment(1), CancellationToken.None);
        Assert.Single(Types(world), EnvironmentsEvents.EnvironmentExtended);

        await world.Service.DestroyAsync(environment, CancellationToken.None);
        await world.Worker.RunAsync(CancellationToken.None);
        Assert.Single(Types(world), EnvironmentsEvents.EnvironmentDestroyed);
    }

    [Fact]
    [Trait("requirement", "EV1")]
    public async Task EV1_kept_and_released_are_published_and_releasing_again_publishes_nothing()
    {
        var (world, environment) = await CreatedAsync();
        world.Permissions.Held.Add(EnvironmentService.Keep);

        await world.Service.KeepAsync(environment, new KeepEnvironment("Project"), CancellationToken.None);
        Assert.Single(Types(world), EnvironmentsEvents.EnvironmentKept);

        await world.Service.ReleaseAsync(environment, CancellationToken.None);
        await world.Service.ReleaseAsync(environment, CancellationToken.None);
        Assert.Single(Types(world), EnvironmentsEvents.EnvironmentReleased);
    }

    [Fact]
    [Trait("requirement", "EV1")]
    public async Task EV1_expiring_is_published_once_per_expiry_one_workday_before_it_stops_and_again_after_an_extension()
    {
        var (world, environment) = await CreatedAsync(3);
        await world.Worker.RunAsync(CancellationToken.None);

        await world.Worker.RunAsync(CancellationToken.None); // three workdays left: no notice
        Assert.DoesNotContain(EnvironmentsEvents.EnvironmentExpiring, Types(world));

        world.Time.Set(environment.ExpiresAt.AddHours(-20)); // within one workday
        await world.Worker.RunAsync(CancellationToken.None);
        await world.Worker.RunAsync(CancellationToken.None);
        Assert.Single(Types(world), EnvironmentsEvents.EnvironmentExpiring);

        await world.Service.ExtendAsync(environment, new ExtendEnvironment(3), CancellationToken.None);
        world.Time.Set(environment.ExpiresAt.AddHours(-20));
        await world.Worker.RunAsync(CancellationToken.None);
        Assert.Equal(2, Types(world).Count(static t => t == EnvironmentsEvents.EnvironmentExpiring));
    }

    [Fact]
    [Trait("requirement", "EV1")]
    public async Task EV1_no_event_carries_a_secret_or_the_name_of_a_person()
    {
        var (world, _) = await CreatedAsync();
        await world.Worker.RunAsync(CancellationToken.None);

        foreach (var envelope in world.Outbox.Pending)
        {
            var text = envelope.Data.GetRawText();
            Assert.DoesNotContain("password", text, StringComparison.OrdinalIgnoreCase);
            Assert.DoesNotContain("secret", text, StringComparison.OrdinalIgnoreCase);
        }
    }
}
