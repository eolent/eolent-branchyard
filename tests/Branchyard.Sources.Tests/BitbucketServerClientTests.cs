using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using Branchyard.Sources.Application;
using Branchyard.Sources.Domain;
using Branchyard.Sources.Infrastructure;

namespace Branchyard.Sources.Tests;

/// <summary>An HTTP handler that answers from a script and records the requests; nothing reaches a network (PRD H9).</summary>
internal sealed class ScriptedHandler(Func<HttpRequestMessage, HttpResponseMessage> answer) : HttpMessageHandler
{
    public List<(Uri Uri, string? Authorization)> Requests { get; } = [];

    protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
    {
        Requests.Add((request.RequestUri!, request.Headers.Authorization?.ToString()));
        return Task.FromResult(answer(request));
    }
}

/// <summary>The recorded answers of the code host client (PRD H9): one folder per host version, one test per failure of H5 and one per difference of H6.</summary>
public sealed class BitbucketServerClientTests
{
    private const string Password = "p4ss-w0rd-value";
    private static readonly CodeHostConnection Connection = new("https://forge.example.test", AuthSchemes.Basic, "ci", Password);

    private static string Fixture(string version, string file) => File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "Fixtures", "bitbucket-" + version, file));

    private static HttpResponseMessage Json(string body, HttpStatusCode status = HttpStatusCode.OK)
        => new(status) { Content = new StringContent(body, Encoding.UTF8, "application/json") };

    private static (BitbucketServerClient Client, ScriptedHandler Handler) Client(Func<HttpRequestMessage, HttpResponseMessage> answer)
    {
        var handler = new ScriptedHandler(answer);
        return (new BitbucketServerClient(new HttpClient(handler)), handler);
    }

    private static async Task<string> FailureOf(Func<Task> call) => (await Assert.ThrowsAsync<CodeHostException>(call)).Code;

    [Theory]
    [InlineData("4.4.1", "4.4.1")]
    [InlineData("8.19.0", "8.19.0")]
    [Trait("requirement", "H6")]
    public async Task The_oldest_supported_version_and_a_newer_one_pass_the_connection_test(string folder, string version)
    {
        var (client, handler) = Client(_ => Json(Fixture(folder, "application-properties.json")));
        Assert.Equal(version, await client.TestConnectionAsync(Connection, default));
        Assert.Equal("/rest/api/1.0/application-properties", handler.Requests.Single().Uri.AbsolutePath);
    }

    [Fact]
    [Trait("requirement", "H6")]
    public async Task A_server_older_than_4_4_1_is_refused_with_unsupportedAnswer()
    {
        var (client, _) = Client(_ => Json(Fixture("4.4.1", "application-properties-too-old.json")));
        Assert.Equal(CodeHostFailures.UnsupportedAnswer, await FailureOf(() => client.TestConnectionAsync(Connection, default)));
    }

    [Theory]
    [InlineData("{\"version\":\"banana\"}")]
    [InlineData("{\"version\":\"\"}")]
    [InlineData("{\"displayName\":\"no version\"}")]
    [InlineData("[]")]
    [Trait("requirement", "H6")]
    public async Task A_version_that_cannot_be_read_is_unsupportedAnswer(string body)
    {
        var (client, _) = Client(_ => Json(body));
        Assert.Equal(CodeHostFailures.UnsupportedAnswer, await FailureOf(() => client.TestConnectionAsync(Connection, default)));
    }

    [Fact]
    [Trait("requirement", "H3")]
    public async Task Every_request_carries_basic_authorisation_built_from_the_connection()
    {
        var (client, handler) = Client(_ => Json(Fixture("4.4.1", "application-properties.json")));
        await client.TestConnectionAsync(Connection, default);
        var expected = "Basic " + Convert.ToBase64String(Encoding.UTF8.GetBytes("ci:" + Password));
        Assert.Equal(expected, handler.Requests.Single().Authorization);
        Assert.DoesNotContain(Password, handler.Requests.Single().Uri.ToString(), StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("4.4.1", "latestChangeset")]
    [InlineData("8.19.0", "latestCommit")]
    [Trait("requirement", "H6")]
    public async Task Open_pull_requests_are_read_from_the_head_field_of_each_version_and_paged(string folder, string field)
    {
        Assert.Contains(field, Fixture(folder, "pull-requests-page1.json"), StringComparison.Ordinal);
        var (client, handler) = Client(request => Json(Fixture(folder, request.RequestUri!.Query.Contains("start=2", StringComparison.Ordinal) ? "pull-requests-page2.json" : "pull-requests-page1.json")));

        var first = await client.ListOpenPullRequestsAsync(Connection, "APP", "shop", 0, default);
        Assert.Equal(2, first.NextStart);
        var second = await client.ListOpenPullRequestsAsync(Connection, "APP", "shop", first.NextStart!.Value, default);
        Assert.Null(second.NextStart);

        var own = first.Items[0];
        Assert.Equal(PullRequestState.Open, own.State);
        Assert.Equal(new ObservedPullRequest(12, "Add the export", "Jane Doe", "feature/export", "master", new string('1', 40), "APP/shop", "https://forge.example.test/projects/APP/repos/shop/pull-requests/12", DateTimeOffset.FromUnixTimeMilliseconds(1765440000000), DateTimeOffset.FromUnixTimeMilliseconds(1765443600000)), own.Observed with { IsDraft = null });
        Assert.Equal("~JDOE/shop-fork", first.Items[1].Observed.FromRepoKey); // a fork (PRD R5): the source branch lives elsewhere
        var last = second.Items.Single().Observed;
        Assert.Null(last.FromRepoKey); // the host did not say where the branch lives; the module treats it as a fork
        Assert.Equal("asmith", last.AuthorName);
        Assert.Equal("old", last.SourceBranch); // from the ref id when there is no displayId
        Assert.Null(last.WebUrl);

        Assert.Equal("/rest/api/1.0/projects/APP/repos/shop/pull-requests", handler.Requests[0].Uri.AbsolutePath);
        Assert.Contains("state=OPEN", handler.Requests[0].Uri.Query, StringComparison.Ordinal);
        Assert.Contains("order=NEWEST", handler.Requests[0].Uri.Query, StringComparison.Ordinal);
        Assert.Contains("start=2", handler.Requests[1].Uri.Query, StringComparison.Ordinal);
    }

    [Fact]
    [Trait("requirement", "R9")]
    public async Task A_server_that_reports_drafts_gives_true_or_false_and_an_old_one_gives_unknown()
    {
        var (newer, _) = Client(_ => Json(Fixture("8.19.0", "pull-requests-page1.json")));
        var page = await newer.ListOpenPullRequestsAsync(Connection, "APP", "shop", 0, default);
        Assert.True(page.Items[0].Observed.IsDraft);
        Assert.False(page.Items[1].Observed.IsDraft);

        Assert.DoesNotContain("draft", Fixture("4.4.1", "pull-requests-page1.json"), StringComparison.Ordinal);
        var (old, _) = Client(_ => Json(Fixture("4.4.1", "pull-requests-page1.json")));
        Assert.All((await old.ListOpenPullRequestsAsync(Connection, "APP", "shop", 0, default)).Items, static item => Assert.Null(item.Observed.IsDraft));
    }

    [Theory]
    [InlineData("4.4.1")]
    [InlineData("8.19.0")]
    [Trait("requirement", "H7")]
    public async Task The_repository_and_its_default_branch_are_one_request_each_so_the_poll_can_count_them(string folder)
    {
        var (client, handler) = Client(request => Json(Fixture(folder, request.RequestUri!.AbsolutePath.EndsWith("/branches/default", StringComparison.Ordinal) ? "default-branch.json" : "repo.json")));

        var repository = await client.GetRepositoryAsync(Connection, "APP", "shop", default);
        Assert.Single(handler.Requests);
        Assert.Equal(("shop", "Shop", "https://forge.example.test/scm/app/shop.git"), (repository.RepoKey, repository.Name, repository.CloneUrl));

        Assert.Equal("master", await client.GetDefaultBranchAsync(Connection, "APP", "shop", default));
        Assert.Equal(2, handler.Requests.Count);
        Assert.Equal("/rest/api/1.0/projects/APP/repos/shop/branches/default", handler.Requests[1].Uri.AbsolutePath);
    }

    [Fact]
    [Trait("requirement", "P2")]
    public async Task A_repository_without_a_default_branch_answers_null_and_other_failures_still_fail()
    {
        var (client, _) = Client(_ => Json("{}", HttpStatusCode.NotFound));
        Assert.Null(await client.GetDefaultBranchAsync(Connection, "APP", "empty", default));
        var (failing, _) = Client(_ => Json("{}", HttpStatusCode.InternalServerError));
        Assert.Equal(CodeHostFailures.Failed, await FailureOf(() => failing.GetDefaultBranchAsync(Connection, "APP", "shop", default)));
    }

    [Theory]
    [InlineData("4.4.1")]
    [InlineData("8.19.0")]
    [Trait("requirement", "R2")]
    public async Task One_pull_request_reports_the_state_the_host_gives(string folder)
    {
        var (client, handler) = Client(_ => Json(Fixture(folder, "pull-request-merged.json")));
        var merged = await client.GetPullRequestAsync(Connection, "APP", "shop", 8, default);
        Assert.Equal(PullRequestState.Merged, merged.State);
        Assert.Equal(8, merged.Observed.Number);
        Assert.Equal("/rest/api/1.0/projects/APP/repos/shop/pull-requests/8", handler.Requests.Single().Uri.AbsolutePath);
    }

    [Fact]
    [Trait("requirement", "R2")]
    public async Task A_declined_pull_request_is_declined()
    {
        var (client, _) = Client(_ => Json(Fixture("4.4.1", "pull-request-declined.json")));
        Assert.Equal(PullRequestState.Declined, (await client.GetPullRequestAsync(Connection, "APP", "shop", 7, default)).State);
    }

    [Theory]
    [InlineData("pull-request-unknown-state.json")]
    [InlineData("pull-request-no-head.json")]
    [InlineData("unexpected.json")]
    [Trait("requirement", "H6")]
    public async Task A_pull_request_the_client_cannot_read_fails_as_a_whole_and_never_with_partial_data(string file)
    {
        var (client, _) = Client(_ => Json(Fixture("4.4.1", file)));
        Assert.Equal(CodeHostFailures.UnsupportedAnswer, await FailureOf(() => client.GetPullRequestAsync(Connection, "APP", "shop", 8, default)));
    }

    [Fact]
    [Trait("requirement", "H6")]
    public async Task One_unreadable_pull_request_in_a_page_fails_the_page()
    {
        var page = Fixture("4.4.1", "pull-requests-page1.json").Replace("\"state\":\"OPEN\",\"open\":true,\"closed\":false,\"createdDate\":1765353600000", "\"state\":\"WEIRD\",\"createdDate\":1765353600000", StringComparison.Ordinal);
        var (client, _) = Client(_ => Json(page));
        Assert.Equal(CodeHostFailures.UnsupportedAnswer, await FailureOf(() => client.ListOpenPullRequestsAsync(Connection, "APP", "shop", 0, default)));
    }

    [Theory]
    [InlineData("4.4.1", "feature/export", "1111111111111111111111111111111111111111")]
    [InlineData("8.19.0", "feature/export-v2", "6666666666666666666666666666666666666666")]
    [Trait("requirement", "K3")]
    public async Task A_branch_head_is_the_exact_branch_among_those_that_match_the_filter(string folder, string branch, string head)
    {
        var (client, handler) = Client(_ => Json(Fixture(folder, "branches.json")));
        Assert.Equal(head, await client.GetBranchHeadAsync(Connection, "APP", "shop", branch, default));
        Assert.Contains("filterText=feature%2Fexport", handler.Requests.Single().Uri.Query, StringComparison.Ordinal);
    }

    [Fact]
    [Trait("requirement", "K3")]
    public async Task A_branch_on_a_later_page_of_the_matches_is_found()
    {
        var firstPage = Fixture("4.4.1", "branches.json").Replace("\"isLastPage\":true", "\"isLastPage\":false,\"nextPageStart\":2", StringComparison.Ordinal);
        var secondPage = "{\"size\":1,\"limit\":100,\"isLastPage\":true,\"start\":2,\"values\":[{\"id\":\"refs/heads/feature\",\"displayId\":\"feature\",\"latestChangeset\":\"7777777777777777777777777777777777777777\"}]}";
        var (client, handler) = Client(request => Json(request.RequestUri!.Query.Contains("start=2", StringComparison.Ordinal) ? secondPage : firstPage));
        Assert.Equal(new string('7', 40), await client.GetBranchHeadAsync(Connection, "APP", "shop", "feature", default));
        Assert.Equal(2, handler.Requests.Count);
    }

    [Fact]
    [Trait("requirement", "H7")]
    public async Task The_search_for_a_branch_stops_at_the_last_page_and_at_a_bound()
    {
        var endless = Fixture("4.4.1", "branches.json").Replace("\"isLastPage\":true", "\"isLastPage\":false,\"nextPageStart\":2", StringComparison.Ordinal);
        var (client, handler) = Client(_ => Json(endless));
        Assert.Equal(CodeHostFailures.NotFound, await FailureOf(() => client.GetBranchHeadAsync(Connection, "APP", "shop", "nothing", default)));
        Assert.Equal(20, handler.Requests.Count);
    }

    [Fact]
    [Trait("requirement", "K3")]
    public async Task A_branch_that_is_not_in_the_answer_is_notFound_even_when_a_longer_name_matches()
    {
        var (client, _) = Client(_ => Json(Fixture("4.4.1", "branches.json")));
        Assert.Equal(CodeHostFailures.NotFound, await FailureOf(() => client.GetBranchHeadAsync(Connection, "APP", "shop", "feature/exp", default)));
    }

    [Fact]
    [Trait("requirement", "P2")]
    public async Task A_browse_address_that_is_not_http_or_https_is_dropped()
    {
        var body = """{"isLastPage":true,"values":[{"slug":"a","name":"A","project":{"key":"APP"},"links":{"self":[{"href":"javascript:alert(1)"}]}},{"slug":"b","name":"B","project":{"key":"APP"},"links":{"self":[{"href":"/relative"}]}}]}""";
        var (client, _) = Client(_ => Json(body));
        var page = await client.ListRepositoriesAsync(Connection, null, 0, default);
        Assert.All(page.Items, static r => Assert.Null(r.WebUrl));
    }

    [Theory]
    [InlineData("4.4.1")]
    [InlineData("8.19.0")]
    [Trait("requirement", "P1")]
    public async Task Repositories_carry_a_clean_https_clone_address_and_the_browse_address(string folder)
    {
        var (client, handler) = Client(_ => Json(Fixture(folder, "repos.json")));
        var page = await client.ListRepositoriesAsync(Connection, null, 0, default);
        Assert.Null(page.NextStart);
        Assert.Equal("/rest/api/1.0/repos", handler.Requests.Single().Uri.AbsolutePath);

        var shop = page.Items[0];
        Assert.Equal(("APP", "shop", "Shop"), (shop.HostKey, shop.RepoKey, shop.Name));
        Assert.Equal("https://forge.example.test/scm/app/shop.git", shop.CloneUrl); // the user name the host puts in the address is removed (PRD P2)
        Assert.Equal("https://forge.example.test/projects/APP/repos/shop/browse", shop.WebUrl);
        Assert.Null(page.Items[1].CloneUrl); // only an ssh address is offered
        Assert.Equal("bare", page.Items[2].Name); // no name: the repository's own key
        Assert.Null(page.Items[2].WebUrl);
    }

    [Fact]
    [Trait("requirement", "P1")]
    public async Task Repositories_of_one_host_key_are_asked_from_that_project()
    {
        var (client, handler) = Client(_ => Json(Fixture("4.4.1", "repos.json")));
        await client.ListRepositoriesAsync(Connection, "A P/P", 5, default);
        Assert.Equal("/rest/api/1.0/projects/A%20P%2FP/repos", handler.Requests.Single().Uri.AbsolutePath, ignoreCase: true);
        Assert.Contains("start=5", handler.Requests.Single().Uri.Query, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData(401, CodeHostFailures.Unauthorised)]
    [InlineData(403, CodeHostFailures.Refused)]
    [InlineData(404, CodeHostFailures.NotFound)]
    [InlineData(429, CodeHostFailures.RateLimited)]
    [InlineData(500, CodeHostFailures.Failed)]
    [InlineData(503, CodeHostFailures.Failed)]
    [InlineData(400, CodeHostFailures.Failed)]
    [InlineData(302, CodeHostFailures.Failed)] // redirects are not followed and are not an answer (PRD H4)
    [Trait("requirement", "H5")]
    public async Task A_status_of_the_host_is_one_stable_failure_name(int status, string expected)
    {
        var (client, _) = Client(_ => Json("{\"errors\":[{\"message\":\"text of the host\"}]}", (HttpStatusCode)status));
        var failure = await Assert.ThrowsAsync<CodeHostException>(() => client.GetPullRequestAsync(Connection, "APP", "shop", 1, default));
        Assert.Equal(expected, failure.Code);
        Assert.DoesNotContain("text of the host", failure.Message, StringComparison.Ordinal); // the host's text never leaves the client
        Assert.DoesNotContain(Password, failure.ToString(), StringComparison.Ordinal);
    }

    [Fact]
    [Trait("requirement", "H5")]
    public async Task Nothing_answering_is_unreachable()
    {
        var (client, _) = Client(_ => throw new HttpRequestException("No route to host"));
        Assert.Equal(CodeHostFailures.Unreachable, await FailureOf(() => client.TestConnectionAsync(Connection, default)));
    }

    [Fact]
    [Trait("requirement", "H5")]
    public async Task A_time_limit_that_passes_is_unreachable_and_a_cancelled_call_is_cancelled()
    {
        var (client, _) = Client(_ => throw new TaskCanceledException("timed out"));
        Assert.Equal(CodeHostFailures.Unreachable, await FailureOf(() => client.TestConnectionAsync(Connection, default)));

        using var cancelled = new CancellationTokenSource();
        await cancelled.CancelAsync();
        var (other, _) = Client(_ => throw new OperationCanceledException(cancelled.Token));
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => other.TestConnectionAsync(Connection, cancelled.Token));
    }

    [Fact]
    [Trait("requirement", "H4")]
    public async Task An_open_circuit_is_unreachable()
    {
        var (client, _) = Client(_ => throw new Polly.CircuitBreaker.BrokenCircuitException());
        Assert.Equal(CodeHostFailures.Unreachable, await FailureOf(() => client.TestConnectionAsync(Connection, default)));
    }

    [Theory]
    [InlineData("not-json.html")]
    [InlineData("unexpected.json")]
    [Trait("requirement", "H5")]
    public async Task An_answer_that_is_not_the_expected_json_is_unsupportedAnswer(string file)
    {
        var (client, _) = Client(_ => Json(Fixture("4.4.1", file)));
        Assert.Equal(CodeHostFailures.UnsupportedAnswer, await FailureOf(() => client.ListOpenPullRequestsAsync(Connection, "APP", "shop", 0, default)));
    }

    [Fact]
    [Trait("requirement", "H3")]
    public async Task A_scheme_other_than_basic_or_a_missing_user_name_calls_nothing()
    {
        var (client, handler) = Client(_ => Json("{}"));
        Assert.Equal(CodeHostFailures.Failed, await FailureOf(() => client.TestConnectionAsync(Connection with { AuthScheme = "bearer" }, default)));
        Assert.Equal(CodeHostFailures.Failed, await FailureOf(() => client.TestConnectionAsync(Connection with { Username = null }, default)));
        Assert.Empty(handler.Requests);
    }

    [Fact]
    [Trait("requirement", "H3")]
    public void The_connection_never_prints_its_password()
    {
        Assert.DoesNotContain(Password, Connection.ToString(), StringComparison.Ordinal);
        Assert.DoesNotContain(Password, new CodeHostException(CodeHostFailures.Failed).ToString(), StringComparison.Ordinal);
    }
}
