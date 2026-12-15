using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Text;
using System.Text.Json.Nodes;
using System.Threading;
using System.Threading.Tasks;
using Branchyard.Environments.Application.Engine;
using Branchyard.Environments.Domain;
using Branchyard.Environments.Infrastructure.Komodo;

namespace Branchyard.Environments.Tests;

/// <summary>An HTTP handler that answers each Komodo request from a script and records what was sent.</summary>
internal sealed class KomodoScript : HttpMessageHandler
{
    private readonly Dictionary<string, Queue<(HttpStatusCode Status, string Body)>> _answers = new(StringComparer.Ordinal);

    public List<(string Path, JsonObject Body, string? Key, string? Secret)> Sent { get; } = [];

    public static string Fixture(string name) => File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "Fixtures", "komodo", name + ".json"));

    public KomodoScript Answer(string path, string fixture, HttpStatusCode status = HttpStatusCode.OK)
    {
        if (!_answers.TryGetValue(path, out var queue))
        {
            _answers[path] = queue = new Queue<(HttpStatusCode, string)>();
        }

        queue.Enqueue((status, Fixture(fixture)));
        return this;
    }

    public IEnumerable<JsonObject> BodiesOf(string path) => Sent.Where(s => s.Path == path).Select(static s => s.Body);

    protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
    {
        var path = request.RequestUri!.AbsolutePath;
        var body = JsonNode.Parse(await request.Content!.ReadAsStringAsync(cancellationToken))!.AsObject();
        Sent.Add((path, body, request.Headers.TryGetValues(KomodoClient.KeyHeader, out var k) ? k.Single() : null, request.Headers.TryGetValues(KomodoClient.SecretHeader, out var s) ? s.Single() : null));
        if (!_answers.TryGetValue(path, out var queue) || queue.Count == 0)
        {
            throw new InvalidOperationException("No answer is scripted for " + path);
        }

        var (status, text) = queue.Count > 1 ? queue.Dequeue() : queue.Peek();
        return new HttpResponseMessage(status) { Content = new StringContent(text, Encoding.UTF8, "application/json") };
    }
}

/// <summary>The Komodo adapter against answers shaped as Komodo Core's API documents them (module map section 5).</summary>
public sealed class KomodoEngineTests
{
    private sealed class Options(string provider = "git.example.test") : IKomodoOptionsSource
    {
        public Task<KomodoOptions> GetAsync(CancellationToken cancellationToken)
            => Task.FromResult(new KomodoOptions(new KomodoConnection(new Uri("http://komodo.test:9120"), "key-1", "secret-1"), "main", provider, "branchyard"));
    }

    private static KomodoEngine Engine(KomodoScript script, string provider = "git.example.test")
        => new(new KomodoClient(new HttpClient(script)), new Options(provider), static (_, _) => Task.CompletedTask);

    private static EngineDeployment Deployment() => new("by-shopa", "services: {}\n",
    [
        new EngineClone("by-shopa-api", "https://git.example.test/shop/api.git", "main", "1111111111111111111111111111111111111111", "/etc/komodo/repos/by-shopa-api"),
        new EngineClone("by-shopa-web", "https://git.example.test/shop/web.git", "feature/cart", "2222222222222222222222222222222222222222", "/etc/komodo/repos/by-shopa-web"),
    ], ["migrate"]);

    [Fact]
    public async Task Deploy_clones_each_component_at_its_commit_then_deploys_one_stack_that_builds()
    {
        var script = new KomodoScript()
            .Answer("/read/GetServer", "GetServer")
            .Answer("/read/ListRepos", "ListReposExisting").Answer("/read/ListRepos", "ListEmpty")
            .Answer("/write/UpdateRepo", "UpdateRepo").Answer("/write/CreateRepo", "CreateRepo")
            .Answer("/execute/CloneRepo", "UpdateQueued").Answer("/execute/CloneRepo", "UpdateQueued")
            .Answer("/read/GetUpdate", "UpdateCloneComplete").Answer("/read/GetUpdate", "UpdateCloneComplete").Answer("/read/GetUpdate", "UpdateDeployComplete")
            .Answer("/read/ListStacks", "ListEmpty")
            .Answer("/write/CreateStack", "CreateStack")
            .Answer("/execute/DeployStack", "UpdateQueued");

        var outcome = await Engine(script).DeployAsync(Deployment(), CancellationToken.None);

        Assert.True(outcome.Succeeded, outcome.FailureText);
        Assert.Equal("6750a1b2c3d4e5f6012345d1", outcome.EngineUpdateId);
        Assert.All(script.Sent, static s => Assert.Equal(("key-1", "secret-1"), (s.Key, s.Secret)));

        // The existing repo is updated by its id, the new one created by its name; both are pinned to the commit.
        var updated = Assert.Single(script.BodiesOf("/write/UpdateRepo"));
        Assert.Equal("6750a1b2c3d4e5f6012345a1", (string?)updated["id"]);
        Assert.Equal("1111111111111111111111111111111111111111", (string?)updated["config"]!["commit"]);
        var created = Assert.Single(script.BodiesOf("/write/CreateRepo"));
        Assert.Equal("by-shopa-web", (string?)created["name"]);
        var config = created["config"]!;
        Assert.Equal("6750a1b2c3d4e5f601234567", (string?)config["server_id"]);
        Assert.Equal("git.example.test", (string?)config["git_provider"]);
        Assert.True((bool?)config["git_https"]);
        Assert.Equal("branchyard", (string?)config["git_account"]);
        Assert.Equal("shop/web", (string?)config["repo"]);
        Assert.Equal("feature/cart", (string?)config["branch"]);
        Assert.Equal("2222222222222222222222222222222222222222", (string?)config["commit"]);
        Assert.Equal("/etc/komodo/repos/by-shopa-web", (string?)config["path"]);

        var stack = Assert.Single(script.BodiesOf("/write/CreateStack"));
        Assert.Equal("by-shopa", (string?)stack["name"]);
        Assert.Equal("services: {}\n", (string?)stack["config"]!["file_contents"]);
        Assert.True((bool?)stack["config"]!["run_build"]);

        // A one-time step that exited does not make the stack unhealthy.
        Assert.Equal(["migrate"], stack["config"]!["ignore_services"]!.AsArray().Select(static n => (string?)n));
        Assert.False((bool?)stack["config"]!["files_on_host"]);
        Assert.Equal("by-shopa", (string?)Assert.Single(script.BodiesOf("/execute/DeployStack"))["stack"]);

        // The stack is deployed only after both clones finished.
        var order = script.Sent.Select(static s => s.Path).ToList();
        Assert.True(order.LastIndexOf("/execute/CloneRepo") < order.IndexOf("/execute/DeployStack"));
    }

    [Fact]
    public async Task A_failed_clone_stops_the_deployment_with_the_engine_s_error_text()
    {
        var script = new KomodoScript()
            .Answer("/read/GetServer", "GetServer")
            .Answer("/read/ListRepos", "ListReposExisting")
            .Answer("/write/UpdateRepo", "UpdateRepo")
            .Answer("/execute/CloneRepo", "UpdateCloneFailed");

        var outcome = await Engine(script).DeployAsync(Deployment(), CancellationToken.None);

        Assert.False(outcome.Succeeded);
        Assert.Equal("Environments.Engine.CloneFailed", outcome.FailureCode);
        Assert.Contains("Authentication failed", outcome.FailureText, StringComparison.Ordinal);
        Assert.Empty(script.BodiesOf("/execute/DeployStack"));
    }

    [Fact]
    public async Task A_failed_build_is_reported_with_the_failed_stage()
    {
        var script = new KomodoScript()
            .Answer("/read/GetServer", "GetServer")
            .Answer("/read/ListRepos", "ListEmpty")
            .Answer("/write/CreateRepo", "CreateRepo")
            .Answer("/execute/CloneRepo", "UpdateCloneComplete")
            .Answer("/read/ListStacks", "ListStacksRunning")
            .Answer("/write/UpdateStack", "CreateStack")
            .Answer("/execute/DeployStack", "UpdateDeployFailed");

        var outcome = await Engine(script).DeployAsync(Deployment(), CancellationToken.None);

        Assert.False(outcome.Succeeded);
        Assert.Equal("Environments.Engine.DeployFailed", outcome.FailureCode);
        Assert.Contains("did not complete successfully", outcome.FailureText, StringComparison.Ordinal);
        Assert.NotNull(outcome.LogTail); // PRD D2: the engine's log of the run, every stage, for diagnosis
        Assert.Contains("(failed)", outcome.LogTail, StringComparison.Ordinal);
        Assert.Equal("6750a1b2c3d4e5f6012345c1", (string?)Assert.Single(script.BodiesOf("/write/UpdateStack"))["id"]);
    }

    [Fact]
    public async Task M1_the_inventory_lists_the_stacks_and_the_clones_under_the_naming_of_Branchyard_and_nothing_else()
    {
        var script = new KomodoScript()
            .Answer("/read/ListStacks", "ListStacksRunning")
            .Answer("/read/ListRepos", "ListReposExisting");

        var inventory = await Engine(script).ListAsync(CancellationToken.None);

        Assert.Equal(["by-shopa"], inventory.Stacks);
        Assert.Equal(["by-shopa-api"], inventory.Clones);
    }

    [Fact]
    public async Task M1_an_inventory_answer_that_is_not_a_list_is_an_engine_error_and_not_an_empty_engine()
    {
        var script = new KomodoScript()
            .Answer("/read/ListStacks", "GetServer")
            .Answer("/read/ListRepos", "ListReposExisting");

        var failure = await Assert.ThrowsAsync<EngineException>(() => Engine(script).ListAsync(CancellationToken.None));

        Assert.Equal("Environments.Engine.UnsupportedAnswer", failure.Code);
    }

    [Fact]
    public async Task M2_prune_asks_the_server_to_remove_unused_images_and_the_build_cache()
    {
        var script = new KomodoScript()
            .Answer("/execute/PruneImages", "UpdateDestroyComplete")
            .Answer("/execute/PruneBuildx", "UpdateDestroyComplete");

        await Engine(script).PruneAsync(CancellationToken.None);

        Assert.Equal("main", (string?)Assert.Single(script.BodiesOf("/execute/PruneImages"))["server"]);
        Assert.Equal("main", (string?)Assert.Single(script.BodiesOf("/execute/PruneBuildx"))["server"]);
    }

    [Fact]
    public async Task M2_a_failed_prune_is_an_engine_error_and_the_cache_is_not_pruned_after_it()
    {
        var script = new KomodoScript()
            .Answer("/execute/PruneImages", "UpdateDeployFailed");

        var failure = await Assert.ThrowsAsync<EngineException>(() => Engine(script).PruneAsync(CancellationToken.None));

        Assert.Equal("Environments.Engine.PruneFailed", failure.Code);
        Assert.Empty(script.BodiesOf("/execute/PruneBuildx"));
    }

    [Fact]
    public async Task M2_the_disks_of_the_server_come_from_its_system_stats()
    {
        var script = new KomodoScript().Answer("/read/GetSystemStats", "GetSystemStats");

        var disks = await Engine(script).DisksAsync(CancellationToken.None);

        Assert.Equal([new EngineDisk("/", 42.5, 100), new EngineDisk("/boot", 0.1, 0.5)], disks);
    }

    [Fact]
    public async Task M2_a_disk_without_a_size_is_an_engine_error_and_not_a_disk_at_zero_percent()
    {
        var script = new KomodoScript().Answer("/read/GetSystemStats", "GetServer"); // an object with no disks list

        var failure = await Assert.ThrowsAsync<EngineException>(() => Engine(script).DisksAsync(CancellationToken.None));

        Assert.Equal("Environments.Engine.UnsupportedAnswer", failure.Code);
    }

    [Fact]
    public async Task Destroy_removes_the_containers_then_the_stack_and_the_clones()
    {
        var script = new KomodoScript()
            .Answer("/read/ListStacks", "ListStacksRunning")
            .Answer("/execute/DestroyStack", "UpdateDestroyComplete")
            .Answer("/write/DeleteStack", "DeleteStack")
            .Answer("/read/ListRepos", "ListReposExisting").Answer("/read/ListRepos", "ListEmpty")
            .Answer("/write/DeleteRepo", "UpdateRepo");

        await Engine(script).DestroyAsync("by-shopa", ["by-shopa-api", "by-shopa-web"], CancellationToken.None);

        var destroy = Assert.Single(script.BodiesOf("/execute/DestroyStack"));
        Assert.Equal("by-shopa", (string?)destroy["stack"]);
        Assert.True((bool?)destroy["remove_orphans"]);
        Assert.Equal("by-shopa", (string?)Assert.Single(script.BodiesOf("/write/DeleteStack"))["id"]);
        Assert.Equal("by-shopa-api", (string?)Assert.Single(script.BodiesOf("/write/DeleteRepo"))["id"]);
    }

    [Fact]
    public async Task Stop_stops_the_containers_of_the_stack_and_removes_nothing()
    {
        var script = new KomodoScript().Answer("/read/ListStacks", "ListStacksRunning").Answer("/execute/StopStack", "UpdateDestroyComplete");

        await Engine(script).StopAsync("by-shopa", CancellationToken.None);

        Assert.Equal("by-shopa", (string?)Assert.Single(script.BodiesOf("/execute/StopStack"))["stack"]);
        Assert.Empty(script.BodiesOf("/write/DeleteStack"));
        Assert.Empty(script.BodiesOf("/execute/DestroyStack"));
    }

    [Fact]
    public async Task Stop_of_a_stack_that_is_not_there_is_not_an_error()
    {
        var script = new KomodoScript().Answer("/read/ListStacks", "ListEmpty");

        await Engine(script).StopAsync("by-shopa", CancellationToken.None);

        Assert.Empty(script.BodiesOf("/execute/StopStack"));
    }

    [Fact]
    public async Task A_stop_the_engine_reports_as_failed_is_an_engine_error()
    {
        var script = new KomodoScript().Answer("/read/ListStacks", "ListStacksRunning").Answer("/execute/StopStack", "UpdateDeployFailed");

        var failure = await Assert.ThrowsAsync<EngineException>(() => Engine(script).StopAsync("by-shopa", CancellationToken.None));

        Assert.Equal("Environments.Engine.StopFailed", failure.Code);
    }

    [Fact]
    public async Task State_of_a_running_stack_is_degraded_when_a_one_time_step_exited_with_an_error()
    {
        var failed = new KomodoScript().Answer("/read/ListStacks", "ListStacksRunning").Answer("/read/ListStackServices", "ListStackServicesStepFailed");
        Assert.Equal(ObservedStates.Degraded, await Engine(failed).GetStateAsync("by-shopa", ["migrate"], CancellationToken.None));
        var done = new KomodoScript().Answer("/read/ListStacks", "ListStacksRunning").Answer("/read/ListStackServices", "ListStackServicesStepDone");
        Assert.Equal(ObservedStates.Running, await Engine(done).GetStateAsync("by-shopa", ["migrate"], CancellationToken.None));
    }

    [Fact]
    public void A_one_time_step_failed_only_when_its_own_container_exited_with_a_code_other_than_0()
    {
        static JsonArray Services(string migrate, string api) => new(
            new JsonObject { ["service"] = "migrate", ["container"] = new JsonObject { ["status"] = migrate } },
            new JsonObject { ["service"] = "api", ["container"] = new JsonObject { ["status"] = api } });

        Assert.True(KomodoEngine.AnyFailed(Services("Exited (137) 1 minute ago", "Up 1 minute"), ["migrate"]));
        Assert.False(KomodoEngine.AnyFailed(Services("Exited (0) 1 minute ago", "Up 1 minute"), ["migrate"]));
        Assert.False(KomodoEngine.AnyFailed(Services("Up 3 seconds", "Up 1 minute"), ["migrate"]));
        Assert.False(KomodoEngine.AnyFailed(Services("Exited (0) 1 minute ago", "Exited (1) 1 minute ago"), ["migrate"]));
    }

    [Fact]
    public async Task A_services_answer_that_is_not_a_list_is_an_engine_error()
    {
        var odd = new KomodoScript().Answer("/read/ListStacks", "ListStacksRunning").Answer("/read/ListStackServices", "CreateStack");
        var failure = await Assert.ThrowsAsync<EngineException>(() => Engine(odd).GetStateAsync("by-shopa", ["migrate"], CancellationToken.None));
        Assert.Equal("Environments.Engine.UnsupportedAnswer", failure.Code);
    }

    [Fact]
    public async Task The_state_is_read_from_the_stack_list()
    {
        var running = new KomodoScript().Answer("/read/ListStacks", "ListStacksRunning");
        Assert.Equal(ObservedStates.Running, await Engine(running).GetStateAsync("by-shopa", [], CancellationToken.None));
        var missing = new KomodoScript().Answer("/read/ListStacks", "ListEmpty");
        Assert.Equal(ObservedStates.Unknown, await Engine(missing).GetStateAsync("by-shopa", [], CancellationToken.None));
        Assert.Equal(ObservedStates.Degraded, KomodoEngine.StateOf("unhealthy"));
        Assert.Equal(ObservedStates.Stopped, KomodoEngine.StateOf("down"));
    }

    [Fact]
    public async Task A_refused_key_is_reported_as_unauthorised()
    {
        var script = new KomodoScript().Answer("/read/ListStacks", "Error", HttpStatusCode.Unauthorized);
        var failure = await Assert.ThrowsAsync<EngineException>(() => Engine(script).GetStateAsync("by-shopa", [], CancellationToken.None));
        Assert.Equal("Environments.Engine.Unauthorised", failure.Code);
    }

    [Theory]
    [InlineData("https://git.example.test/scm/shop/api.git", "git.example.test/scm", "git.example.test/scm", "shop/api", true)]
    [InlineData("http://git.example.test:7990/scm/shop/api.git", "", "git.example.test:7990", "scm/shop/api", false)]
    public void The_clone_address_is_split_into_provider_and_repository(string url, string setting, string provider, string repo, bool https)
        => Assert.Equal((provider, repo, https), KomodoEngine.GitAddress(url, setting));

    [Fact]
    public void A_clone_address_outside_the_provider_is_refused()
        => Assert.Equal("Environments.Engine.BadCloneAddress", Assert.Throws<EngineException>(() => KomodoEngine.GitAddress("https://other.example.test/shop/api.git", "git.example.test")).Code);
}
