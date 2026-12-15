using System;
using System.Threading;
using System.Threading.Tasks;
using Branchyard.Environments.Application;
using Branchyard.Environments.Application.Engine;
using Branchyard.Environments.Domain;
using Environment = Branchyard.Environments.Domain.Environment;

namespace Branchyard.Environments.Tests;

/// <summary>The log tail of a deployment (PRD D2, D5) and the maintenance job that clears it (PRD M3).</summary>
public sealed class EnvironmentMaintenanceTests
{
    private static async Task<(World World, Environment Environment, Deployment Deployment, string Secret)> DeployedWithLogAsync(bool succeeds = true)
    {
        var world = new World();
        world.Configuration.Max = 5;
        var (environment, deployment) = await world.Service.CreateAsync(new CreateEnvironment("Cart review", Templates.VersionId, null, null), CancellationToken.None);
        var secret = world.Secrets.Reveal(environment.Id, environment.ProtectedSecret!)!["dbPassword"];
        var log = "== Deploy Stack ==\nstarting with password " + secret + "\nall services up\n";
        world.Engine.Outcome = succeeds ? new EngineOutcome(true, null, null, "u1", log) : new EngineOutcome(false, "Environments.Engine.DeployFailed", "failed", "u1", log);
        await world.Worker.RunAsync(CancellationToken.None);
        return (world, environment, deployment, secret);
    }

    [Fact]
    [Trait("requirement", "D2")]
    public async Task D2_a_finished_deployment_keeps_the_end_of_the_engines_log_with_every_secret_replaced_by_its_name()
    {
        var (_, _, deployment, secret) = await DeployedWithLogAsync();

        Assert.NotNull(deployment.LogTail);
        Assert.DoesNotContain(secret, deployment.LogTail, StringComparison.Ordinal);
        Assert.Contains(GeneratedSecrets.Placeholder("dbPassword"), deployment.LogTail, StringComparison.Ordinal);
        Assert.Contains("all services up", deployment.LogTail, StringComparison.Ordinal);
    }

    [Fact]
    [Trait("requirement", "D2")]
    public async Task D2_a_failed_deployment_keeps_its_log_tail_too()
    {
        var (_, _, deployment, secret) = await DeployedWithLogAsync(succeeds: false);

        Assert.Equal(DeploymentStates.Failed, deployment.State);
        Assert.Contains("all services up", deployment.LogTail, StringComparison.Ordinal);
        Assert.DoesNotContain(secret, deployment.LogTail, StringComparison.Ordinal);
    }

    [Fact]
    [Trait("requirement", "D2")]
    public async Task D2_a_log_longer_than_the_column_is_cut_to_its_end_after_the_secrets_are_replaced()
    {
        var world = new World();
        world.Configuration.Max = 5;
        var (_, deployment) = await world.Service.CreateAsync(new CreateEnvironment("Cart review", Templates.VersionId, null, null), CancellationToken.None);
        world.Engine.Outcome = new EngineOutcome(true, null, null, "u1", new string('x', EnvironmentLimits.LogTail * 2) + "THE END");

        await world.Worker.RunAsync(CancellationToken.None);

        Assert.Equal(EnvironmentLimits.LogTail, deployment.LogTail!.Length);
        Assert.EndsWith("THE END", deployment.LogTail, StringComparison.Ordinal);
    }

    [Fact]
    [Trait("requirement", "M3")]
    public async Task M3_the_job_clears_the_log_tail_of_deployments_finished_more_than_the_retention_ago_and_changes_nothing_else()
    {
        var (world, _, deployment, _) = await DeployedWithLogAsync();
        var summary = deployment.FailureSummary;
        var state = deployment.State;
        var compose = deployment.ComposeText;

        world.Time.Advance(TimeSpan.FromDays(6));
        Assert.Equal(0, await world.Maintenance.ClearLogTailsAsync(CancellationToken.None));
        Assert.NotNull(deployment.LogTail);

        world.Time.Advance(TimeSpan.FromDays(2));
        Assert.Equal(1, await world.Maintenance.ClearLogTailsAsync(CancellationToken.None));

        Assert.Null(deployment.LogTail);
        Assert.Equal(world.Time.GetUtcNow(), deployment.LogTailClearedAt);
        Assert.Equal(state, deployment.State);
        Assert.Equal(summary, deployment.FailureSummary);
        Assert.Equal(compose, deployment.ComposeText);
    }

    [Fact]
    [Trait("requirement", "M3")]
    public async Task M3_the_job_is_safe_to_run_again_and_follows_the_retention_setting_and_keeps_the_tail_after_destroy_until_then()
    {
        var (world, environment, deployment, _) = await DeployedWithLogAsync();
        world.Configuration.LogRetentionDays = 30;
        await world.Service.DestroyAsync(environment, CancellationToken.None);
        await world.Worker.RunAsync(CancellationToken.None);

        world.Time.Advance(TimeSpan.FromDays(10));
        Assert.Equal(0, await world.Maintenance.ClearLogTailsAsync(CancellationToken.None));
        Assert.NotNull(deployment.LogTail); // D2: kept after destroy

        world.Time.Advance(TimeSpan.FromDays(25));
        Assert.Equal(1, await world.Maintenance.ClearLogTailsAsync(CancellationToken.None));
        Assert.Equal(0, await world.Maintenance.ClearLogTailsAsync(CancellationToken.None));
        Assert.Single(world.Store.Deployments, static d => d.LogTailClearedAt is not null);
    }

    [Fact]
    [Trait("requirement", "M3")]
    public async Task M3_a_long_gap_is_worked_off_in_pages_and_every_old_tail_is_cleared()
    {
        var world = new World();
        for (var n = 0; n < (EnvironmentMaintenance.PageSize * 2) + 7; n++)
        {
            world.Store.Deployments.Add(new Deployment { Id = Guid.NewGuid(), EnvironmentId = Guid.NewGuid(), LogTail = "old", FinishedAt = world.Time.GetUtcNow().AddDays(-30) });
        }

        Assert.Equal((EnvironmentMaintenance.PageSize * 2) + 7, await world.Maintenance.ClearLogTailsAsync(CancellationToken.None));
        Assert.All(world.Store.Deployments, static d => Assert.Null(d.LogTail));
    }
}
