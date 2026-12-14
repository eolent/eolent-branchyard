using System;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Branchyard.Environments.Application;
using Branchyard.Environments.Application.Database;
using Branchyard.Environments.Application.Engine;
using Branchyard.Environments.Application.Rendering;
using Branchyard.Environments.Domain;
using Environment = Branchyard.Environments.Domain.Environment;

namespace Branchyard.Environments.Tests;

/// <summary>The worker (the job <c>Environments.Work</c>) over a recording engine.</summary>
public sealed class EnvironmentWorkerTests
{
    private static async Task<(World World, Environment Environment, Deployment Deployment)> CreatedAsync()
    {
        var world = new World();
        var (environment, deployment) = await world.Service.CreateAsync(new CreateEnvironment("Cart review", Templates.VersionId, null, null), CancellationToken.None);
        return (world, environment, deployment);
    }

    [Fact]
    public async Task D1_a_queued_deployment_is_rendered_cloned_and_deployed()
    {
        var (world, environment, deployment) = await CreatedAsync();
        var result = await world.Worker.RunAsync(CancellationToken.None);

        Assert.Equal(1, result.Deployed);
        Assert.Equal(DeploymentStates.Succeeded, deployment.State);
        Assert.Equal(ObservedStates.Running, environment.ObservedState);
        var sent = Assert.Single(world.Engine.Deployed);
        Assert.Equal("by-shopa", sent.StackName);
        Assert.Equal(["by-shopa-migrator", "by-shopa-api", "by-shopa-web"], sent.Clones.Select(static c => c.Name));
        Assert.All(sent.Clones, static c => Assert.Equal("/etc/komodo/repos/" + c.Name, c.Directory));
        Assert.Equal(new string('a', 40), sent.Clones[0].Commit);
    }

    [Fact]
    public async Task D5_the_engine_gets_the_secret_and_the_stored_rendering_only_its_placeholder()
    {
        var (world, environment, deployment) = await CreatedAsync();
        await world.Worker.RunAsync(CancellationToken.None);
        var secret = world.Secrets.Reveal(environment.Id, environment.ProtectedSecret!)!["dbPassword"];
        Assert.Contains(secret, Assert.Single(world.Engine.Deployed).ComposeText, StringComparison.Ordinal);
        Assert.DoesNotContain(secret, deployment.ComposeText, StringComparison.Ordinal);
        Assert.Contains(GeneratedSecrets.Placeholder("dbPassword"), deployment.ComposeText, StringComparison.Ordinal);
        Assert.Equal(64, deployment.ComposeDigest!.Length);
    }

    [Fact]
    public async Task D2_a_failure_keeps_the_engine_s_text_with_the_secrets_redacted()
    {
        var (world, environment, deployment) = await CreatedAsync();
        var secret = world.Secrets.Reveal(environment.Id, environment.ProtectedSecret!)!["dbPassword"];
        world.Engine.Outcome = new EngineOutcome(false, "Environments.Engine.DeployFailed", "build failed: password " + secret + " rejected", "update-2");

        var result = await world.Worker.RunAsync(CancellationToken.None);

        Assert.Equal(1, result.Failed);
        Assert.Equal(DeploymentStates.Failed, deployment.State);
        Assert.Equal("Environments.Engine.DeployFailed", deployment.FailureCode);
        Assert.Equal("build failed: password [secret:dbPassword] rejected", deployment.FailureSummary);
        Assert.Equal(ObservedStates.Failed, environment.ObservedState);
    }

    [Fact]
    public async Task D4_a_refused_rendering_fails_the_deployment_before_the_engine_is_called()
    {
        var (world, environment, deployment) = await CreatedAsync();
        environment.DefinitionSnapshot = environment.DefinitionSnapshot.Replace("\"none\"", "\"sqlserver\"", StringComparison.Ordinal);
        await world.Worker.RunAsync(CancellationToken.None);
        Assert.Equal("Environments.Render.DatabaseNotConfigured", deployment.FailureCode);
        Assert.Empty(world.Engine.Deployed);
    }

    [Fact]
    public async Task D1_a_deployment_cut_off_while_building_fails_on_the_next_run()
    {
        var (world, _, deployment) = await CreatedAsync();
        deployment.State = DeploymentStates.Building;
        await world.Worker.RunAsync(CancellationToken.None);
        Assert.Equal("Environments.Deploy.Interrupted", deployment.FailureCode);
        Assert.Empty(world.Engine.Deployed);
    }

    [Fact]
    public async Task E6_destroy_removes_the_stack_and_the_clones_and_forgets_the_secrets()
    {
        var (world, environment, _) = await CreatedAsync();
        await world.Worker.RunAsync(CancellationToken.None);
        await world.Service.DestroyAsync(environment, CancellationToken.None);
        var result = await world.Worker.RunAsync(CancellationToken.None);

        Assert.Equal(1, result.Destroyed);
        var (stack, clones) = Assert.Single(world.Engine.Destroyed);
        Assert.Equal("by-shopa", stack);
        Assert.Equal(["by-shopa-migrator", "by-shopa-api", "by-shopa-web"], clones);
        Assert.NotNull(environment.DestroyedAt);
        Assert.Equal(ObservedStates.Destroyed, environment.ObservedState);
        Assert.Null(environment.ProtectedSecret);
    }

    [Fact]
    public async Task E4_the_observed_state_follows_the_engine()
    {
        var (world, environment, _) = await CreatedAsync();
        await world.Worker.RunAsync(CancellationToken.None);
        world.Engine.State = ObservedStates.Degraded;
        await world.Worker.RunAsync(CancellationToken.None);
        Assert.Equal(ObservedStates.Degraded, environment.ObservedState);
    }

    [Fact]
    public void D5_redaction_covers_encoded_forms_and_cuts_after_redacting()
    {
        var secrets = new System.Collections.Generic.Dictionary<string, string> { ["p"] = "abcDEF123" };
        var base64 = Convert.ToBase64String(System.Text.Encoding.UTF8.GetBytes("abcDEF123"));
        Assert.Equal("x [secret:p] y [secret:p]", GeneratedSecrets.Redact("x abcDEF123 y " + base64, secrets, 100));
        Assert.Equal("[secret:p]", GeneratedSecrets.Redact("abcDEF123", secrets, 10));
    }

    private static async Task<(World World, Environment Environment, Deployment Deployment)> WithDatabaseAsync()
    {
        var world = new World();
        world.Templates.Definition = ComposeRendererTests.WithDatabase();
        var (environment, deployment) = await world.Service.CreateAsync(new CreateEnvironment("Cart review", Templates.VersionId, null, null), CancellationToken.None);
        return (world, environment, deployment);
    }

    [Fact]
    [Trait("requirement", "D6")]
    public async Task D6_the_database_and_login_are_made_before_the_engine_is_called()
    {
        var (world, environment, deployment) = await WithDatabaseAsync();

        await world.Worker.RunAsync(CancellationToken.None);

        Assert.Equal(DeploymentStates.Succeeded, deployment.State);
        Assert.Equal(["db.ensure", "engine.deploy"], world.Database.Calls);
        var spec = Assert.Single(world.Database.Ensured);
        Assert.Equal("shop_shopa", spec.Name);
        Assert.Equal("by_shopa", spec.Login);
        Assert.Equal("Czech_CI_AS", spec.Collation);
        Assert.Equal(world.Secrets.Reveal(environment.Id, environment.ProtectedSecret!)![ComposeRenderer.DatabasePasswordSecret], spec.Password);
        var sent = Assert.Single(world.Engine.Deployed).ComposeText;
        Assert.Contains("Server=sqlserver,1433;Database=shop_shopa;User ID=by_shopa;Password=" + spec.Password, sent, StringComparison.Ordinal);
    }

    [Fact]
    [Trait("requirement", "D5")]
    public async Task D5_the_stored_rendering_shows_the_database_password_only_as_its_placeholder()
    {
        var (world, _, deployment) = await WithDatabaseAsync();

        await world.Worker.RunAsync(CancellationToken.None);

        var password = Assert.Single(world.Database.Ensured).Password;
        Assert.DoesNotContain(password, deployment.ComposeText, StringComparison.Ordinal);
        Assert.Contains("Password=" + GeneratedSecrets.Placeholder(ComposeRenderer.DatabasePasswordSecret) + ";", deployment.ComposeText, StringComparison.Ordinal);
    }

    [Fact]
    [Trait("requirement", "D6")]
    public async Task D6_a_failure_to_make_the_database_fails_the_deployment_and_calls_no_engine_with_the_password_redacted()
    {
        var (world, environment, deployment) = await WithDatabaseAsync();
        var password = world.Secrets.Reveal(environment.Id, environment.ProtectedSecret!)![ComposeRenderer.DatabasePasswordSecret];
        world.Database.Failure = new DatabaseAdminException("Environments.Database.Failed", "The database server refused: login " + password + " rejected");

        var result = await world.Worker.RunAsync(CancellationToken.None);

        Assert.Equal(1, result.Failed);
        Assert.Equal(DeploymentStates.Failed, deployment.State);
        Assert.Equal("Environments.Database.Failed", deployment.FailureCode);
        Assert.DoesNotContain(password, deployment.FailureSummary, StringComparison.Ordinal);
        Assert.Contains("[secret:database.password]", deployment.FailureSummary, StringComparison.Ordinal);
        Assert.Empty(world.Engine.Deployed);
    }

    [Fact]
    [Trait("requirement", "D6")]
    public async Task D6_a_server_that_is_not_set_up_fails_the_deployment_with_a_reason()
    {
        var (world, _, deployment) = await WithDatabaseAsync();
        world.Configuration.Database = null;

        await world.Worker.RunAsync(CancellationToken.None);

        Assert.Equal("Environments.Database.NotConfigured", deployment.FailureCode);
        Assert.Empty(world.Database.Ensured);
        Assert.Empty(world.Engine.Deployed);
    }

    [Fact]
    [Trait("requirement", "D6")]
    public async Task D6_destroy_drops_the_database_and_login_after_the_engine_and_not_before()
    {
        var (world, environment, _) = await WithDatabaseAsync();
        await world.Worker.RunAsync(CancellationToken.None);
        world.Database.Calls.Clear();

        await world.Service.DestroyAsync(environment, CancellationToken.None);
        var result = await world.Worker.RunAsync(CancellationToken.None);

        Assert.Equal(1, result.Destroyed);
        Assert.Equal(["engine.destroy", "db.drop"], world.Database.Calls);
        Assert.Equal(("shop_shopa", "by_shopa"), Assert.Single(world.Database.Dropped));
        Assert.NotNull(environment.DestroyedAt);
    }

    [Fact]
    [Trait("requirement", "D6")]
    public async Task D6_a_failed_drop_leaves_the_environment_not_destroyed_and_the_next_run_tries_again()
    {
        var (world, environment, _) = await WithDatabaseAsync();
        await world.Worker.RunAsync(CancellationToken.None);
        await world.Service.DestroyAsync(environment, CancellationToken.None);
        world.Database.Failure = new DatabaseAdminException("Environments.Database.Failed", "The database server cannot be used: timeout");

        var first = await world.Worker.RunAsync(CancellationToken.None);

        Assert.Equal(0, first.Destroyed);
        Assert.Null(environment.DestroyedAt);
        Assert.Contains("timeout", environment.ObservationNote, StringComparison.Ordinal);
        Assert.NotNull(environment.ProtectedSecret);

        world.Database.Failure = null;
        var second = await world.Worker.RunAsync(CancellationToken.None);

        Assert.Equal(1, second.Destroyed);
        Assert.NotNull(environment.DestroyedAt);
        Assert.Null(environment.ProtectedSecret);
    }

    [Fact]
    [Trait("requirement", "D6")]
    public async Task D6_a_destroy_stuck_on_missing_database_settings_says_so_in_the_note()
    {
        var (world, environment, _) = await WithDatabaseAsync();
        await world.Worker.RunAsync(CancellationToken.None);
        await world.Service.DestroyAsync(environment, CancellationToken.None);
        world.Database.Failure = new DatabaseAdminException("Environments.Database.NotConfigured", "Set the settings Environments.Database.Address.");

        await world.Worker.RunAsync(CancellationToken.None);

        Assert.Null(environment.DestroyedAt);
        Assert.Contains("database settings are missing", environment.ObservationNote, StringComparison.Ordinal);
        Assert.Contains("Environments.Database.Address", environment.ObservationNote, StringComparison.Ordinal);
    }

    [Fact]
    [Trait("requirement", "D6")]
    public async Task D6_an_environment_without_a_database_never_calls_the_server()
    {
        var (world, environment, _) = await CreatedAsync();
        await world.Worker.RunAsync(CancellationToken.None);
        await world.Service.DestroyAsync(environment, CancellationToken.None);
        await world.Worker.RunAsync(CancellationToken.None);

        Assert.DoesNotContain(world.Database.Calls, static c => c.StartsWith("db.", StringComparison.Ordinal));
        Assert.Null(environment.DatabaseName);
    }
}
