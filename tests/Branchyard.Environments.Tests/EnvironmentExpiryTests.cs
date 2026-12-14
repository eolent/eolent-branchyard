using System;
using System.Threading;
using System.Threading.Tasks;
using Branchyard.Environments.Application;
using Branchyard.Environments.Domain;
using Eolent.Kernel.Errors;
using Environment = Branchyard.Environments.Domain.Environment;

namespace Branchyard.Environments.Tests;

/// <summary>Workdays, the expiry, extending, and the grace period before a stopped environment is destroyed (PRD E5).</summary>
public sealed class EnvironmentExpiryTests
{
    private static readonly DateTimeOffset Monday = new(2026, 12, 14, 10, 0, 0, TimeSpan.Zero);

    private static async Task<string> CodeOf(Func<Task> action) => (await Assert.ThrowsAsync<EolentException>(action)).Code;

    private static async Task<(World World, Environment Environment)> RunningAsync(int? workdays = null)
    {
        var world = new World();
        world.Configuration.Max = 5;
        var (environment, _) = await world.Service.CreateAsync(new CreateEnvironment("Cart review", Templates.VersionId, null, null, workdays), CancellationToken.None);
        await world.Worker.RunAsync(CancellationToken.None);
        return (world, environment);
    }

    [Theory]
    [InlineData(2026, 12, 14, 1, 2026, 12, 15)] // Monday + 1 = Tuesday
    [InlineData(2026, 12, 14, 3, 2026, 12, 17)] // Monday + 3 = Thursday
    [InlineData(2026, 12, 17, 3, 2026, 12, 22)] // Thursday + 3 = Tuesday (the weekend is skipped)
    [InlineData(2026, 12, 18, 1, 2026, 12, 21)] // Friday + 1 = Monday
    [InlineData(2026, 12, 19, 1, 2026, 12, 21)] // Saturday + 1 = Monday
    [InlineData(2026, 12, 14, 10, 2026, 12, 28)] // two weeks
    [Trait("requirement", "E5")]
    public void E5_workdays_skip_saturday_and_sunday_and_keep_the_time_of_day(int y, int m, int d, int count, int ey, int em, int ed)
    {
        var from = new DateTimeOffset(y, m, d, 10, 0, 0, TimeSpan.Zero);

        Assert.Equal(new DateTimeOffset(ey, em, ed, 10, 0, 0, TimeSpan.Zero), Workdays.Add(from, count));
        Assert.Equal(count, Workdays.Between(from, Workdays.Add(from, count)));
    }

    [Fact]
    [Trait("requirement", "E5")]
    public void E5_the_workdays_left_are_whole_days_and_never_negative()
    {
        Assert.Equal(0, Workdays.Between(Monday, Monday));
        Assert.Equal(0, Workdays.Between(Monday, Monday.AddHours(23)));
        Assert.Equal(1, Workdays.Between(Monday, Monday.AddHours(25)));
        Assert.Equal(0, Workdays.Between(Monday, Monday.AddDays(-3)));
        Assert.Equal(0, Workdays.Add(Monday, 0).CompareTo(Monday));
    }

    [Fact]
    [Trait("requirement", "E5")]
    public async Task E5_a_new_environment_lives_the_default_workdays_or_the_ones_asked_for()
    {
        var (_, byDefault) = await RunningAsync();
        var (_, asked) = await RunningAsync(5);

        Assert.Equal(Workdays.Add(Monday, 3), byDefault.ExpiresAt);
        Assert.Equal(Workdays.Add(Monday, 5), asked.ExpiresAt);
    }

    [Fact]
    [Trait("requirement", "E5")]
    public async Task E5_a_life_beyond_the_longest_or_below_one_is_refused()
    {
        var world = new World();

        Assert.Equal("Environments.Environments.ExpiryTooFar", await CodeOf(() => world.Service.CreateAsync(new CreateEnvironment("A", Templates.VersionId, null, null, 11), CancellationToken.None)));
        await Assert.ThrowsAsync<EolentValidationException>(() => world.Service.CreateAsync(new CreateEnvironment("A", Templates.VersionId, null, null, 0), CancellationToken.None));
    }

    [Fact]
    [Trait("requirement", "E5")]
    public async Task E5_an_environment_past_its_expiry_is_stopped_by_the_worker_with_its_data_kept()
    {
        var (world, environment) = await RunningAsync(1);
        world.Time.Set(environment.ExpiresAt.AddMinutes(-1));
        await world.Worker.RunAsync(CancellationToken.None);
        Assert.Equal(WantedStates.Running, environment.WantedState);

        world.Time.Set(environment.ExpiresAt.AddMinutes(1));
        var result = await world.Worker.RunAsync(CancellationToken.None);

        Assert.Equal(WantedStates.Stopped, environment.WantedState);
        Assert.Equal(world.Time.GetUtcNow(), environment.StoppedAt);
        Assert.Equal(1, result.Stopped);
        Assert.Equal(ObservedStates.Stopped, environment.ObservedState);
        Assert.Empty(world.Engine.Destroyed);
        Assert.Empty(world.Database.Dropped);
    }

    [Fact]
    [Trait("requirement", "E5")]
    public async Task E5_a_stopped_environment_is_destroyed_after_the_grace_from_its_last_stop()
    {
        var (world, environment) = await RunningAsync(1);
        world.Time.Set(environment.ExpiresAt.AddMinutes(1));
        await world.Worker.RunAsync(CancellationToken.None);
        var stoppedAt = environment.StoppedAt!.Value;
        Assert.Equal(Workdays.Add(stoppedAt, 3), environment.DestroyAtOf(3));

        world.Time.Set(Workdays.Add(stoppedAt, 3).AddMinutes(-1));
        await world.Worker.RunAsync(CancellationToken.None);
        Assert.Equal(WantedStates.Stopped, environment.WantedState);

        world.Time.Set(Workdays.Add(stoppedAt, 3).AddMinutes(1));
        var result = await world.Worker.RunAsync(CancellationToken.None);

        Assert.Equal(1, result.Destroyed);
        Assert.NotNull(environment.DestroyedAt);
        Assert.Single(world.Engine.Destroyed);
    }

    [Fact]
    [Trait("requirement", "E5")]
    public async Task E5_starting_clears_the_countdown_and_the_next_stop_begins_a_new_one()
    {
        var (world, environment) = await RunningAsync(1);
        world.Time.Set(environment.ExpiresAt.AddMinutes(1));
        await world.Worker.RunAsync(CancellationToken.None);
        var firstStop = environment.StoppedAt!.Value;

        world.Time.Set(Workdays.Add(firstStop, 2));
        await world.Service.StartAsync(environment, new StartEnvironment(null), CancellationToken.None);
        Assert.Null(environment.StoppedAt);
        Assert.Null(environment.DestroyAtOf(3));
        Assert.True(environment.ExpiresAt > world.Time.GetUtcNow(), "an expired environment gets a new life when it is started");
        await world.Worker.RunAsync(CancellationToken.None);

        await world.Service.StopAsync(environment, CancellationToken.None);

        Assert.Equal(world.Time.GetUtcNow(), environment.StoppedAt);
        Assert.Equal(Workdays.Add(world.Time.GetUtcNow(), 3), environment.DestroyAtOf(3));
        world.Time.Set(Workdays.Add(firstStop, 3).AddMinutes(1)); // past the first countdown, inside the second
        await world.Worker.RunAsync(CancellationToken.None);
        Assert.Equal(WantedStates.Stopped, environment.WantedState);
    }

    [Fact]
    [Trait("requirement", "E5")]
    public async Task E5_extending_adds_workdays_to_the_expiry_and_never_beyond_the_longest_life()
    {
        var (world, environment) = await RunningAsync(3);

        await world.Service.ExtendAsync(environment, new ExtendEnvironment(4), CancellationToken.None);

        Assert.Equal(Workdays.Add(Monday, 7), environment.ExpiresAt);
        Assert.Equal("Environments.Environments.ExpiryTooFar", await CodeOf(() => world.Service.ExtendAsync(environment, new ExtendEnvironment(4), CancellationToken.None)));
        Assert.Equal(Workdays.Add(Monday, 7), environment.ExpiresAt);

        await world.Service.ExtendAsync(environment, new ExtendEnvironment(3), CancellationToken.None);
        Assert.Equal(10, Workdays.Between(Monday, environment.ExpiresAt));
    }

    [Fact]
    [Trait("requirement", "E5")]
    public async Task E5_the_longest_life_is_a_moment_and_not_whole_workdays()
    {
        var (world, environment) = await RunningAsync(10); // expires on a Monday at 10:00, two weeks on
        world.Time.Set(Monday.AddHours(2)); // two hours later: the longest life from now ends at 12:00 that Monday, and "10 whole workdays" ends at 12:00 too
        var before = environment.ExpiresAt;

        // One more workday is Tuesday 10:00: after the longest life (Monday 12:00), though Between() still counts 10 whole workdays.
        Assert.Equal("Environments.Environments.ExpiryTooFar", await CodeOf(() => world.Service.ExtendAsync(environment, new ExtendEnvironment(1), CancellationToken.None)));
        Assert.Equal(before, environment.ExpiresAt);
    }

    [Fact]
    [Trait("requirement", "E5")]
    public async Task E5_extending_counts_from_now_when_the_expiry_has_passed_but_the_worker_has_not_yet_stopped_it()
    {
        var (world, environment) = await RunningAsync(1);
        world.Time.Set(environment.ExpiresAt.AddHours(2));

        await world.Service.ExtendAsync(environment, new ExtendEnvironment(2), CancellationToken.None);

        Assert.Equal(Workdays.Add(world.Time.GetUtcNow(), 2), environment.ExpiresAt);
        await world.Worker.RunAsync(CancellationToken.None);
        Assert.Equal(WantedStates.Running, environment.WantedState);
    }

    [Fact]
    [Trait("requirement", "E5")]
    public async Task E5_a_stopped_or_destroyed_environment_cannot_be_extended_and_a_zero_extension_is_refused()
    {
        var (world, environment) = await RunningAsync();
        await Assert.ThrowsAsync<EolentValidationException>(() => world.Service.ExtendAsync(environment, new ExtendEnvironment(0), CancellationToken.None));

        await world.Service.StopAsync(environment, CancellationToken.None);
        Assert.Equal("Environments.Environments.Stopped", await CodeOf(() => world.Service.ExtendAsync(environment, new ExtendEnvironment(1), CancellationToken.None)));

        await world.Service.DestroyAsync(environment, CancellationToken.None);
        Assert.Equal("Environments.Environments.Destroyed", await CodeOf(() => world.Service.ExtendAsync(environment, new ExtendEnvironment(1), CancellationToken.None)));
    }

    [Fact]
    [Trait("requirement", "E5")]
    public async Task E5_a_waiting_deployment_of_an_expiring_environment_is_cancelled()
    {
        var (world, environment) = await RunningAsync(1);
        var waiting = await world.Service.RedeployAsync(environment, new RedeployEnvironment(null), CancellationToken.None);
        world.Time.Set(environment.ExpiresAt.AddMinutes(1));

        await world.Worker.RunAsync(CancellationToken.None);

        Assert.Equal(DeploymentStates.Cancelled, waiting.State);
        Assert.Single(world.Engine.Deployed);
    }
}
