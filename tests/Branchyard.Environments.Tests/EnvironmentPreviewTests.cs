using System;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Branchyard.Environments.Application;
using Branchyard.Environments.Domain;
using Eolent.Kernel.Errors;
using Environment = Branchyard.Environments.Domain.Environment;

namespace Branchyard.Environments.Tests;

/// <summary>The preview: the rendering an environment would get now, secrets as placeholders, nothing changed (PRD D9).</summary>
public sealed class EnvironmentPreviewTests
{
    private const string NewHead = "eeeeeeeeeeeeeeeeeeeeeeeeeeeeeeeeeeeeeeee";

    private static async Task<(World World, Environment Environment, Deployment Deployment)> DeployedAsync()
    {
        var world = new World();
        world.Configuration.Max = 5;
        var (environment, deployment) = await world.Service.CreateAsync(
            new CreateEnvironment("Cart review", Templates.VersionId, null, [new ComponentChoice("web", Sources.OpenPullRequest, null)], null), CancellationToken.None);
        await world.Worker.RunAsync(CancellationToken.None);
        return (world, environment, deployment);
    }

    [Fact]
    [Trait("requirement", "D9")]
    public async Task D9_the_preview_is_the_rendering_of_a_deployment_made_now_with_secrets_as_placeholders()
    {
        var (world, environment, deployment) = await DeployedAsync();
        var secret = world.Secrets.Reveal(environment.Id, environment.ProtectedSecret!)!["dbPassword"];

        var preview = await world.Service.PreviewAsync(environment, CancellationToken.None);

        Assert.Equal(deployment.ComposeText, preview.Compose); // nothing moved: the same text as the stored rendering
        Assert.Equal(deployment.ComposeDigest, preview.Digest);
        Assert.DoesNotContain(secret, preview.Compose, StringComparison.Ordinal);
        Assert.Contains(GeneratedSecrets.Placeholder("dbPassword"), preview.Compose, StringComparison.Ordinal);
    }

    [Fact]
    [Trait("requirement", "D9")]
    public async Task D9_the_preview_resolves_the_refs_anew_and_changes_nothing()
    {
        var (world, environment, _) = await DeployedAsync();
        world.Sources.Move(NewHead);
        var commits = world.Unit.Commits;
        var updatedAt = environment.UpdatedAt;
        var version = environment.Version;

        var preview = await world.Service.PreviewAsync(environment, CancellationToken.None);

        Assert.Equal(NewHead, preview.Slots.Single(static s => s.Component == "web").Commit);
        Assert.Equal(commits, world.Unit.Commits);
        Assert.Equal(updatedAt, environment.UpdatedAt);
        Assert.Equal(version, environment.Version);
        Assert.Single(await world.Store.DeploymentsAsync(environment.Id, CancellationToken.None));
        Assert.Single(world.Engine.Deployed);
    }

    [Fact]
    [Trait("requirement", "D9")]
    public async Task D9_a_stopped_environment_can_be_previewed_and_a_destroyed_one_cannot()
    {
        var (world, environment, _) = await DeployedAsync();
        await world.Service.StopAsync(environment, CancellationToken.None);
        Assert.NotEmpty((await world.Service.PreviewAsync(environment, CancellationToken.None)).Compose);

        await world.Service.DestroyAsync(environment, CancellationToken.None);
        var failure = await Assert.ThrowsAsync<EolentException>(() => world.Service.PreviewAsync(environment, CancellationToken.None));
        Assert.Equal("Environments.Environments.Destroyed", failure.Code);
    }

    [Fact]
    [Trait("requirement", "D9")]
    public async Task D9_the_preview_of_a_database_template_equals_the_stored_rendering_and_without_the_settings_is_refused()
    {
        var world = new World();
        world.Templates.Definition = ComposeRendererTests.WithDatabase();
        var (environment, deployment) = await world.Service.CreateAsync(new CreateEnvironment("Cart review", Templates.VersionId, null, null), CancellationToken.None);
        await world.Worker.RunAsync(CancellationToken.None);

        var preview = await world.Service.PreviewAsync(environment, CancellationToken.None);
        Assert.Equal(deployment.ComposeText, preview.Compose);
        Assert.Equal(deployment.ComposeDigest, preview.Digest);

        world.Configuration.Database = null;
        var failure = await Assert.ThrowsAsync<EolentException>(() => world.Service.PreviewAsync(environment, CancellationToken.None));
        Assert.Equal("Environments.Database.NotConfigured", failure.Code);
        Assert.Equal(422, failure.Status);
    }

    [Fact]
    [Trait("requirement", "D9")]
    public async Task D9_the_preview_of_a_pinned_slot_equals_the_stored_rendering_though_the_head_moved()
    {
        var world = new World();
        world.Configuration.Max = 5;
        var (environment, deployment) = await world.Service.CreateAsync(
            new CreateEnvironment("Cart review", Templates.VersionId, null, [new ComponentChoice("web", Sources.OpenPullRequest, null, true)], null), CancellationToken.None);
        await world.Worker.RunAsync(CancellationToken.None);
        world.Sources.Move(NewHead);

        var preview = await world.Service.PreviewAsync(environment, CancellationToken.None);

        Assert.Equal(deployment.ComposeText, preview.Compose);
        Assert.NotEqual(NewHead, preview.Slots.Single(static s => s.Component == "web").Commit);
    }
}
