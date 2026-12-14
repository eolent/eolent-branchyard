using System;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Branchyard.Environments.Application;
using Branchyard.Environments.Domain;
using Branchyard.Templates.Contracts;
using Eolent.Kernel.Authorization;
using Eolent.Kernel.Errors;

namespace Branchyard.Environments.Tests;

/// <summary>The use cases of environments over fakes of the store, the templates, the sources and the engine: the rules are tested without a database.</summary>
public sealed class EnvironmentServiceTests
{
    private static CreateEnvironment Request(string name = "Cart review", string? hostName = null, params ComponentChoice[] components)
        => new(name, Templates.VersionId, hostName, components);

    private static async Task<string> CodeOf(Func<Task> action) => (await Assert.ThrowsAsync<EolentException>(action)).Code;

    [Fact]
    public async Task E1_L1_an_environment_is_created_with_a_resolved_commit_for_every_built_component()
    {
        var world = new World();
        var (environment, deployment) = await world.Service.CreateAsync(
            Request(components: [new ComponentChoice("web", Sources.OpenPullRequest, null), new ComponentChoice("api", null, "feature/x")]), CancellationToken.None);

        Assert.Equal("shopa", environment.HostName);
        Assert.Equal("by-shopa", environment.EngineStackName);
        Assert.Equal(WantedStates.Running, environment.WantedState);
        Assert.Equal(Callers.Owner.ToString(), environment.OwnerSubject);
        Assert.Equal(DeploymentStates.Queued, deployment.State);
        var slots = EnvironmentService.SlotsOf(deployment);
        Assert.Equal(["migrator", "api", "web"], slots.Select(static s => s.Component));
        Assert.Equal((RefKinds.DefaultBranch, "main", new string('a', 40)), (slots[0].RefKind, slots[0].Branch, slots[0].Commit));
        Assert.Equal((RefKinds.Branch, "feature/x", new string('b', 40)), (slots[1].RefKind, slots[1].Branch, slots[1].Commit));
        Assert.Equal((RefKinds.PullRequest, "feature/cart", 42), (slots[2].RefKind, slots[2].Branch, slots[2].PullRequestNumber));
        Assert.Equal(1, world.Unit.Commits);
    }

    [Fact]
    public async Task D5_the_generated_secrets_are_kept_protected_and_never_in_the_snapshot()
    {
        var world = new World();
        var (environment, _) = await world.Service.CreateAsync(Request(), CancellationToken.None);
        var secrets = world.Secrets.Reveal(environment.Id, environment.ProtectedSecret!)!;
        Assert.Equal(32, secrets["dbPassword"].Length);
        Assert.DoesNotContain(secrets["dbPassword"], environment.DefinitionSnapshot, StringComparison.Ordinal);
    }

    [Fact]
    [Trait("requirement", "D6")]
    public async Task D6_an_environment_of_a_template_with_a_database_gets_its_name_login_and_password()
    {
        var world = new World();
        world.Templates.Definition = ComposeRendererTests.WithDatabase();

        var (environment, _) = await world.Service.CreateAsync(Request(), CancellationToken.None);

        Assert.Equal("shop_shopa", environment.DatabaseName);
        Assert.Equal("by_shopa", environment.DatabaseLogin);
        var secrets = world.Secrets.Reveal(environment.Id, environment.ProtectedSecret!)!;
        var password = secrets[Application.Rendering.ComposeRenderer.DatabasePasswordSecret];
        Assert.Matches("^[A-Za-z0-9]{35}$", password);
        Assert.True(password.Any(char.IsUpper) && password.Any(char.IsLower) && password.Any(char.IsDigit), "the server's complexity rule");
        Assert.DoesNotContain(password, environment.DefinitionSnapshot, StringComparison.Ordinal);
    }

    [Fact]
    [Trait("requirement", "D6")]
    public async Task D6_an_environment_of_a_template_without_a_database_has_none()
    {
        var world = new World();

        var (environment, _) = await world.Service.CreateAsync(Request(), CancellationToken.None);

        Assert.Null(environment.DatabaseName);
        Assert.Null(environment.DatabaseLogin);
        Assert.DoesNotContain(Application.Rendering.ComposeRenderer.DatabasePasswordSecret, world.Secrets.Reveal(environment.Id, environment.ProtectedSecret!)!.Keys);
    }

    [Theory]
    [InlineData("shop_{{env}}", "shop_shopa")]
    [InlineData("{{ env }}_db", "shopa_db")]
    [InlineData("a_{{env}}_{{env}}", "a_shopa_shopa")]
    public void D6_the_database_name_is_the_pattern_with_the_host_name(string pattern, string expected)
        => Assert.Equal(expected, EnvironmentService.DatabaseNameOf(pattern, "shopa"));

    [Fact]
    [Trait("requirement", "D6")]
    public void D6_a_database_name_that_comes_out_too_long_is_refused()
        => Assert.Equal("Environments.Environments.DatabaseNameInvalid", Assert.Throws<EolentException>(() => EnvironmentService.DatabaseNameOf(new string('a', 99) + "{{env}}", "shopa")).Code);

    [Fact]
    public async Task E2_the_requested_host_name_is_used_when_it_is_free_and_refused_outside_the_pool()
    {
        var world = new World();
        world.Configuration.Max = 5;
        var (first, _) = await world.Service.CreateAsync(Request("one", "shopb"), CancellationToken.None);
        Assert.Equal("shopb", first.HostName);
        var (second, _) = await world.Service.CreateAsync(Request("two", "shopb"), CancellationToken.None);
        Assert.Equal("shopa", second.HostName);
        Assert.Equal("Environments.Environments.NoHostName", await CodeOf(() => world.Service.CreateAsync(Request("three"), CancellationToken.None)));
        await Assert.ThrowsAsync<EolentValidationException>(() => world.Service.CreateAsync(Request("four", "elsewhere"), CancellationToken.None));
    }

    [Fact]
    public async Task E1_the_limit_of_environments_is_kept()
    {
        var world = new World();
        await world.Service.CreateAsync(Request("one"), CancellationToken.None);
        Assert.Equal("Environments.Environments.LimitReached", await CodeOf(() => world.Service.CreateAsync(Request("two"), CancellationToken.None)));
    }

    [Fact]
    public async Task E1_the_name_is_unique_among_living_environments_regardless_of_case()
    {
        var world = new World();
        world.Configuration.Max = 5;
        await world.Service.CreateAsync(Request("Cart"), CancellationToken.None);
        Assert.Equal("Environments.Environments.NameTaken", await CodeOf(() => world.Service.CreateAsync(Request("cart"), CancellationToken.None)));
    }

    [Fact]
    public async Task E1_only_a_published_version_of_an_active_template_is_offered()
    {
        var world = new World();
        world.Templates.VersionState = TemplateVersionStates.Retired;
        Assert.Equal("Environments.Environments.VersionNotOffered", await CodeOf(() => world.Service.CreateAsync(Request(), CancellationToken.None)));
        Assert.Empty(await world.Service.OptionsAsync(CancellationToken.None));
        world.Templates.VersionState = TemplateVersionStates.Published;
        world.Templates.State = "inactive";
        Assert.Equal("Environments.Environments.VersionNotOffered", await CodeOf(() => world.Service.CreateAsync(Request(), CancellationToken.None)));
    }

    [Fact]
    public async Task L2_a_pull_request_from_a_fork_or_of_another_repository_is_refused()
    {
        var world = new World();
        Assert.Equal("Environments.Environments.PullRequestFromFork",
            await CodeOf(() => world.Service.CreateAsync(Request(components: new ComponentChoice("web", Sources.ForkPullRequest, null)), CancellationToken.None)));
        Assert.Equal("Environments.Environments.PullRequestOtherRepository",
            await CodeOf(() => world.Service.CreateAsync(Request(components: new ComponentChoice("api", Sources.OpenPullRequest, null)), CancellationToken.None)));
    }

    [Fact]
    public async Task L1_a_missing_branch_or_a_failing_code_host_is_refused_with_its_reason()
    {
        var world = new World();
        Assert.Equal("Environments.Environments.BranchNotFound",
            await CodeOf(() => world.Service.CreateAsync(Request(components: new ComponentChoice("api", null, "missing")), CancellationToken.None)));
        world.Sources.HeadFailure = "Sources.CodeHost.Unreachable";
        Assert.Equal("Environments.Environments.CodeHostFailed", await CodeOf(() => world.Service.CreateAsync(Request(), CancellationToken.None)));
        Assert.Empty(world.Store.Environments);
    }

    [Fact]
    public async Task L1_a_choice_for_an_image_or_unknown_component_is_refused()
    {
        var world = new World();
        await Assert.ThrowsAsync<EolentValidationException>(() => world.Service.CreateAsync(Request(components: new ComponentChoice("nothing", null, "main")), CancellationToken.None));
        await Assert.ThrowsAsync<EolentValidationException>(() => world.Service.CreateAsync(Request(components: new ComponentChoice("web", Sources.OpenPullRequest, "main")), CancellationToken.None));
    }

    [Fact]
    public async Task E3_only_the_owner_or_a_holder_of_ChangeAny_destroys_an_environment()
    {
        var world = new World();
        var (environment, _) = await world.Service.CreateAsync(Request(), CancellationToken.None);
        world.Callers.Current = new Caller(PrincipalKind.User, Callers.Other, null, null);
        await Assert.ThrowsAsync<EolentException>(() => world.Service.DestroyAsync(environment, CancellationToken.None));
        Assert.Equal(WantedStates.Running, environment.WantedState);
        world.Permissions.Held.Add(EnvironmentService.ChangeAny);
        await world.Service.DestroyAsync(environment, CancellationToken.None);
        Assert.Equal(WantedStates.Destroyed, environment.WantedState);
        Assert.Equal(DeploymentStates.Cancelled, Assert.Single(world.Store.Deployments).State);
    }

    [Fact]
    public async Task L5_a_redeploy_keeps_the_refs_of_the_last_deployment_and_refuses_a_second_waiting_one()
    {
        var world = new World();
        var (environment, first) = await world.Service.CreateAsync(Request(components: new ComponentChoice("web", Sources.OpenPullRequest, null)), CancellationToken.None);
        Assert.Equal("Environments.Environments.DeploymentWaiting", await CodeOf(() => world.Service.RedeployAsync(environment, new RedeployEnvironment(null), CancellationToken.None)));
        first.State = DeploymentStates.Succeeded;
        var second = await world.Service.RedeployAsync(environment, new RedeployEnvironment([new ComponentChoice("api", null, "feature/y")]), CancellationToken.None);
        var slots = EnvironmentService.SlotsOf(second);
        Assert.Equal(2, second.Sequence);
        Assert.Equal(RefKinds.PullRequest, slots.Single(static s => s.Component == "web").RefKind);
        Assert.Equal("feature/y", slots.Single(static s => s.Component == "api").Branch);
    }

    [Fact]
    public async Task E6_a_destroyed_environment_frees_its_host_name_once_the_worker_removed_it()
    {
        var world = new World();
        var (environment, _) = await world.Service.CreateAsync(Request(), CancellationToken.None);
        await world.Service.DestroyAsync(environment, CancellationToken.None);
        Assert.Equal("Environments.Environments.LimitReached", await CodeOf(() => world.Service.CreateAsync(Request("again"), CancellationToken.None)));
        await world.Worker.RunAsync(CancellationToken.None);
        var (again, _) = await world.Service.CreateAsync(Request("again"), CancellationToken.None);
        Assert.Equal("shopa", again.HostName);
    }
}
