using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Branchyard.Sources.Application;
using Branchyard.Sources.Contracts;
using Branchyard.Sources.Domain;
using Eolent.Kernel.Errors;
using Eolent.Kernel.Settings;
using Microsoft.Extensions.Logging.Abstractions;

namespace Branchyard.Sources.Tests;

/// <summary>A code host that answers from tables a test fills: no HTTP, one call counted per request the poll makes.</summary>
internal sealed class ScriptedForge : ICodeHostClient
{
    public Dictionary<string, List<HostPullRequest>> Open { get; } = new(StringComparer.OrdinalIgnoreCase);

    public Dictionary<(string Repo, int Number), HostPullRequest> ById { get; } = [];

    public Dictionary<string, HostRepository> Repositories { get; } = new(StringComparer.OrdinalIgnoreCase);

    public Dictionary<string, string> Branches { get; } = [];

    /// <summary>A failure for every call about a repository (<c>key/slug</c>), or for every call (<c>*</c>).</summary>
    public Dictionary<string, CodeHostException> Failures { get; } = [];

    public int PageSize { get; set; } = 100;

    public List<string> Calls { get; } = [];

    private void Enter(string call, string hostKey, string repoKey)
    {
        var repo = hostKey + "/" + repoKey;
        Calls.Add(call + " " + repo);
        if (Failures.TryGetValue("*", out var all))
        {
            throw all;
        }

        if (Failures.TryGetValue(repo, out var failure))
        {
            throw failure;
        }
    }

    public Task<string> TestConnectionAsync(CodeHostConnection connection, CancellationToken cancellationToken) => Task.FromResult("4.4.1");

    public Task<HostPage<HostRepository>> ListRepositoriesAsync(CodeHostConnection connection, string? hostKey, int start, CancellationToken cancellationToken) => throw new NotSupportedException();

    public Task<HostRepository> GetRepositoryAsync(CodeHostConnection connection, string hostKey, string repoKey, CancellationToken cancellationToken)
    {
        Enter("repo", hostKey, repoKey);
        return Task.FromResult(Repositories.TryGetValue(hostKey + "/" + repoKey, out var repository) ? repository : new HostRepository(hostKey, repoKey, repoKey, null, null, null));
    }

    public Task<string?> GetDefaultBranchAsync(CodeHostConnection connection, string hostKey, string repoKey, CancellationToken cancellationToken)
    {
        Enter("default", hostKey, repoKey);
        return Task.FromResult(Repositories.TryGetValue(hostKey + "/" + repoKey, out var repository) ? repository.DefaultBranch : null);
    }

    public Task<HostPage<HostPullRequest>> ListOpenPullRequestsAsync(CodeHostConnection connection, string hostKey, string repoKey, int start, CancellationToken cancellationToken)
    {
        Enter("list", hostKey, repoKey);
        var all = Open.TryGetValue(hostKey + "/" + repoKey, out var list) ? list : [];
        var items = all.Skip(start).Take(PageSize).ToList();
        return Task.FromResult(new HostPage<HostPullRequest>(items, start + PageSize < all.Count ? start + PageSize : null));
    }

    public Task<HostPullRequest> GetPullRequestAsync(CodeHostConnection connection, string hostKey, string repoKey, int number, CancellationToken cancellationToken)
    {
        Enter("get", hostKey, repoKey);
        return ById.TryGetValue((hostKey + "/" + repoKey, number), out var pr) ? Task.FromResult(pr) : throw new CodeHostException(CodeHostFailures.NotFound);
    }

    public Task<string> GetBranchHeadAsync(CodeHostConnection connection, string hostKey, string repoKey, string branch, CancellationToken cancellationToken)
    {
        Enter("branch", hostKey, repoKey);
        return Branches.TryGetValue(branch, out var head) ? Task.FromResult(head) : throw new CodeHostException(CodeHostFailures.NotFound);
    }

    public static HostPullRequest Pr(int number, string title = "A change", string head = "aaaa", string repo = "acme/api", string state = PullRequestState.Open)
        => new(new ObservedPullRequest(number, title, "Jane Doe", "feature/" + number, "main", head, repo, "https://forge.example.test/pr/" + number, Fixture.Start, Fixture.Start), state);
}

/// <summary>The poll over lists in memory and a scripted host (PRD R1 to R5, R7, H5, H7; ERD section 4).</summary>
public sealed class PollTests
{
    private static CreateSource NewSource(string name, string url) => new(null, name, url, null, "ci", "s3cret-value");

    private static async Task<(Fixture Fixture, ScriptedForge Forge, PollService Poll, Source Source, Project Project)> StartAsync(int projects = 1)
    {
        var fixture = new Fixture();
        fixture.Configuration.Rules = new SourceAddressRules(false, ["forge.example.test", "other.example.test"]);
        var source = await fixture.SourceService().CreateAsync(NewSource("Main forge", "https://forge.example.test"), default);
        Project? first = null;
        for (var i = 0; i < projects; i++)
        {
            var project = await fixture.ProjectService().CreateAsync(new CreateProject(source.Id, "acme", i == 0 ? "api" : "repo" + i, "Repo " + i, "https://forge.example.test/scm/acme/api.git", null, null, true), default);
            first ??= project;
        }

        var forge = new ScriptedForge();
        return (fixture, forge, fixture.PollService(forge), source, first!);
    }

    private static string[] Types(Fixture fixture) => [.. fixture.Outbox.Pending.Select(static e => e.Type)];

    [Fact]
    [Trait("requirement", "R2")]
    public async Task A_pull_request_seen_for_the_first_time_is_stored_with_an_event_and_the_project_and_source_record_success()
    {
        var (fixture, forge, poll, source, project) = await StartAsync();
        forge.Open["acme/api"] = [ScriptedForge.Pr(1), ScriptedForge.Pr(2, repo: "acme/api-fork")];
        var before = Types(fixture).Length;

        var result = await poll.PollAllAsync(default);

        var summary = Assert.Single(result);
        Assert.Equal((1, 0, 0, 0, 2, 0, 0), (summary.ProjectsPolled, summary.ProjectsFailed, summary.ProjectsSkipped, summary.ProjectsLeft, summary.Created, summary.Updated, summary.Closed));
        Assert.Equal(2, fixture.PullRequests.Count);
        Assert.False(fixture.PullRequests.Single(p => p.Number == 1).IsFromFork);
        Assert.True(fixture.PullRequests.Single(p => p.Number == 2).IsFromFork); // PRD R5
        Assert.Equal(2, Types(fixture).Skip(before).Count(static t => t == SourcesEvents.PullRequestCreated));
        Assert.Equal((PollStatus.Ok, 0, Fixture.Start), (source.LastPollStatus, source.ConsecutiveFailures, source.LastPolledAt));
        Assert.Equal((PollStatus.Ok, Fixture.Start, null), (project.LastPollStatus, project.LastPolledAt, project.LastPollError));
    }

    [Fact]
    [Trait("requirement", "R3")]
    public async Task A_second_identical_poll_changes_nothing_and_publishes_nothing()
    {
        var (fixture, forge, poll, _, _) = await StartAsync();
        forge.Open["acme/api"] = [ScriptedForge.Pr(1), ScriptedForge.Pr(2)];
        await poll.PollAllAsync(default);
        var events = fixture.Outbox.Pending.Count;
        var rows = fixture.PullRequests.Select(static p => (p.Id, p.Title, p.HeadCommit, p.State, p.UpdatedAt)).ToList();
        fixture.Time.Now += TimeSpan.FromMinutes(2);

        var second = Assert.Single(await poll.PollAllAsync(default));

        Assert.Equal((0, 0, 0), (second.Created, second.Updated, second.Closed));
        Assert.Equal(events, fixture.Outbox.Pending.Count);
        Assert.Equal(rows, fixture.PullRequests.Select(static p => (p.Id, p.Title, p.HeadCommit, p.State, p.UpdatedAt)).ToList());
        Assert.All(fixture.PullRequests, p => Assert.Equal(fixture.Time.Now, p.LastSeenAt)); // seen again, nothing else
    }

    [Fact]
    [Trait("requirement", "R2")]
    public async Task A_new_head_commit_or_title_updates_the_row_and_the_event_carries_the_commit_and_no_title()
    {
        var (fixture, forge, poll, _, _) = await StartAsync();
        forge.Open["acme/api"] = [ScriptedForge.Pr(1, "Old title", "aaaa")];
        await poll.PollAllAsync(default);
        forge.Open["acme/api"] = [ScriptedForge.Pr(1, "New title", "bbbb")];

        await poll.PollAllAsync(default);

        Assert.Equal(("New title", "bbbb"), (fixture.PullRequests[0].Title, fixture.PullRequests[0].HeadCommit));
        var updated = Assert.Single(fixture.Outbox.Pending, static e => e.Type == SourcesEvents.PullRequestUpdated);
        Assert.Equal("bbbb", updated.Data.GetProperty("headCommit").GetString());
        Assert.Equal(System.Text.Json.JsonValueKind.Null, updated.Data.GetProperty("isDraft").ValueKind); // PRD R9 and section 7: the flag rides along, unknown here
        Assert.DoesNotContain("title", updated.Data.GetRawText(), StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("Jane", updated.Data.GetRawText(), StringComparison.Ordinal); // PRD R8
    }

    [Theory]
    [InlineData(PullRequestState.Merged, PullRequestState.Merged)]
    [InlineData(PullRequestState.Declined, PullRequestState.Declined)]
    [Trait("requirement", "R2")]
    public async Task A_pull_request_that_left_the_list_takes_the_state_the_host_reports_and_is_kept(string reported, string expected)
    {
        var (fixture, forge, poll, _, _) = await StartAsync();
        forge.Open["acme/api"] = [ScriptedForge.Pr(1), ScriptedForge.Pr(2)];
        await poll.PollAllAsync(default);
        forge.Open["acme/api"] = [ScriptedForge.Pr(2)];
        forge.ById[("acme/api", 1)] = ScriptedForge.Pr(1, state: reported);

        var result = Assert.Single(await poll.PollAllAsync(default));

        Assert.Equal(1, result.Closed);
        var row = fixture.PullRequests.Single(static p => p.Number == 1);
        Assert.Equal(expected, row.State);
        Assert.NotNull(row.ClosedAt);
        Assert.Contains(fixture.Outbox.Pending, static e => e.Type == SourcesEvents.PullRequestClosed);
        Assert.Equal(2, fixture.PullRequests.Count);
    }

    [Fact]
    [Trait("requirement", "R2")]
    public async Task A_pull_request_the_host_no_longer_knows_is_gone()
    {
        var (fixture, forge, poll, _, _) = await StartAsync();
        forge.Open["acme/api"] = [ScriptedForge.Pr(1)];
        await poll.PollAllAsync(default);
        forge.Open["acme/api"] = [];

        await poll.PollAllAsync(default);

        Assert.Equal(PullRequestState.Gone, fixture.PullRequests.Single().State);
    }

    [Fact]
    [Trait("requirement", "R2")]
    public async Task A_closed_pull_request_that_is_listed_as_open_again_returns_to_open()
    {
        var (fixture, forge, poll, _, _) = await StartAsync();
        forge.Open["acme/api"] = [ScriptedForge.Pr(1)];
        await poll.PollAllAsync(default);
        forge.Open["acme/api"] = [];
        forge.ById[("acme/api", 1)] = ScriptedForge.Pr(1, state: PullRequestState.Declined);
        await poll.PollAllAsync(default);
        Assert.Equal(PullRequestState.Declined, fixture.PullRequests.Single().State);

        forge.Open["acme/api"] = [ScriptedForge.Pr(1)];
        await poll.PollAllAsync(default);

        Assert.Equal(PullRequestState.Open, fixture.PullRequests.Single().State);
        Assert.Null(fixture.PullRequests.Single().ClosedAt);
        Assert.Single(fixture.PullRequests);
    }

    [Fact]
    [Trait("requirement", "R2")]
    public async Task When_the_host_cannot_answer_about_a_vanished_pull_request_the_row_stays_open_and_the_project_fails()
    {
        var (fixture, forge, poll, _, project) = await StartAsync();
        forge.Open["acme/api"] = [ScriptedForge.Pr(1)];
        await poll.PollAllAsync(default);
        forge.Open["acme/api"] = [];
        forge.Failures["*"] = new CodeHostException(CodeHostFailures.Unreachable); // not even the single lookup answers

        await poll.PollAllAsync(default);

        Assert.Equal(PullRequestState.Open, fixture.PullRequests.Single().State); // never "gone" because of an outage
        Assert.Equal(PollStatus.Failed, project.LastPollStatus);
    }

    [Fact]
    [Trait("requirement", "R4")]
    public async Task A_failing_source_does_not_stop_the_others_and_its_failure_is_recorded_without_the_hosts_text()
    {
        var (fixture, forge, poll, first, _) = await StartAsync();
        var second = await fixture.SourceService().CreateAsync(NewSource("Other forge", "https://other.example.test"), default);
        await fixture.ProjectService().CreateAsync(new CreateProject(second.Id, "ops", "tools", "Tools", "https://other.example.test/scm/ops/tools.git", null, null, true), default);
        forge.Open["ops/tools"] = [ScriptedForge.Pr(7, repo: "ops/tools")];
        forge.Failures["acme/api"] = new CodeHostException(CodeHostFailures.Unreachable);

        var results = await poll.PollAllAsync(default);

        Assert.Equal(2, results.Count);
        Assert.Equal((PollStatus.Failed, 1), (first.LastPollStatus, first.ConsecutiveFailures));
        Assert.StartsWith("unreachable", first.LastPollError, StringComparison.Ordinal);
        Assert.DoesNotContain("s3cret-value", first.LastPollError, StringComparison.Ordinal);
        Assert.Equal((PollStatus.Ok, 0), (second.LastPollStatus, second.ConsecutiveFailures));
        Assert.Equal(7, fixture.PullRequests.Single().Number);

        await poll.PollAllAsync(default); // still down: the failures count up, and a success resets them
        Assert.Equal(2, first.ConsecutiveFailures);
        forge.Failures.Clear();
        await poll.PollAllAsync(default);
        Assert.Equal((PollStatus.Ok, 0, null), (first.LastPollStatus, first.ConsecutiveFailures, first.LastPollError));
    }

    [Fact]
    [Trait("requirement", "R4")]
    public async Task One_missing_repository_fails_only_that_project_and_the_next_one_is_still_polled()
    {
        var (fixture, forge, poll, source, first) = await StartAsync(projects: 2);
        forge.Failures["acme/api"] = new CodeHostException(CodeHostFailures.NotFound);
        forge.Open["acme/repo1"] = [ScriptedForge.Pr(5, repo: "acme/repo1")];

        var result = Assert.Single(await poll.PollAllAsync(default));

        Assert.Equal((1, 1), (result.ProjectsPolled, result.ProjectsFailed));
        Assert.Equal((PollStatus.Failed, "notFound"), (first.LastPollStatus, first.LastPollError![..8]));
        Assert.Equal(5, fixture.PullRequests.Single().Number);
        Assert.Equal(PollStatus.Failed, source.LastPollStatus);
    }

    [Theory]
    [InlineData(CodeHostFailures.Unreachable)]
    [InlineData(CodeHostFailures.Unauthorised)]
    [InlineData(CodeHostFailures.RateLimited)]
    [Trait("requirement", "H5")]
    public async Task A_failure_of_the_whole_source_stops_asking_it_for_the_other_projects(string failure)
    {
        var (_, forge, poll, source, _) = await StartAsync(projects: 3);
        forge.Failures["*"] = new CodeHostException(failure);

        var result = Assert.Single(await poll.PollAllAsync(default));

        Assert.Equal((0, 1, 2, failure), (result.ProjectsPolled, result.ProjectsFailed, result.ProjectsLeft, result.Failure));
        Assert.Single(forge.Calls); // one request, not three
        Assert.StartsWith(failure, source.LastPollError, StringComparison.Ordinal);
    }

    [Fact]
    [Trait("requirement", "H7")]
    public async Task A_poll_that_runs_out_of_requests_leaves_the_rest_with_older_times_and_the_next_poll_starts_with_them()
    {
        var (fixture, forge, poll, source, first) = await StartAsync(projects: 2);
        var second = fixture.Projects.Single(static p => p.RepoKey == "repo1");
        fixture.Configuration.MaxRequests = 4; // a project needs three: its repository, its default branch and one page
        forge.Open["acme/api"] = [ScriptedForge.Pr(1)];
        forge.Open["acme/repo1"] = [ScriptedForge.Pr(2, repo: "acme/repo1")];

        var firstRun = Assert.Single(await poll.PollAllAsync(default));

        Assert.Equal((1, 1), (firstRun.ProjectsPolled, firstRun.ProjectsLeft));
        Assert.Equal(PollStatus.Ok, first.LastPollStatus);
        Assert.Equal((PollStatus.Never, null), (second.LastPollStatus, second.LastPolledAt)); // nothing half done, no partial state
        Assert.Single(fixture.PullRequests);
        Assert.Equal(PollStatus.Ok, source.LastPollStatus); // not a failure

        fixture.Time.Now += TimeSpan.FromMinutes(2);
        forge.Calls.Clear();
        await poll.PollAllAsync(default);
        Assert.StartsWith("repo acme/repo1", forge.Calls[0], StringComparison.Ordinal); // the one polled least recently goes first
        Assert.Equal(2, fixture.PullRequests.Count);
    }

    [Fact]
    [Trait("requirement", "H7")]
    public async Task Every_page_is_read_before_anything_is_applied()
    {
        var (fixture, forge, poll, _, _) = await StartAsync();
        forge.PageSize = 2;
        forge.Open["acme/api"] = [.. Enumerable.Range(1, 5).Select(n => ScriptedForge.Pr(n))];

        await poll.PollAllAsync(default);

        Assert.Equal(5, fixture.PullRequests.Count);
        Assert.Equal(3, forge.Calls.Count(static c => c.StartsWith("list", StringComparison.Ordinal)));
    }

    [Fact]
    [Trait("requirement", "P2")]
    public async Task The_poll_refreshes_the_display_name_and_the_default_branch_and_publishes_one_project_event()
    {
        var (fixture, forge, poll, _, project) = await StartAsync();
        forge.Repositories["acme/api"] = new HostRepository("acme", "api", "The API", "develop", null, null);
        var before = Types(fixture).Count(static t => t == SourcesEvents.ProjectUpdated);

        await poll.PollAllAsync(default);

        Assert.Equal(("The API", "develop"), (project.Name, project.DefaultBranch));
        Assert.Equal(before + 1, Types(fixture).Count(static t => t == SourcesEvents.ProjectUpdated));
        await poll.PollAllAsync(default);
        Assert.Equal(before + 1, Types(fixture).Count(static t => t == SourcesEvents.ProjectUpdated)); // nothing changed the second time
    }

    [Fact]
    [Trait("requirement", "R1")]
    public async Task Only_active_sources_with_a_credential_and_followed_active_projects_are_polled()
    {
        var (fixture, forge, poll, source, project) = await StartAsync(projects: 2);
        var notFollowed = fixture.Projects.Single(static p => p.RepoKey == "repo1");
        notFollowed.SetFollowed(false);
        var deactivated = await fixture.SourceService().CreateAsync(NewSource("Old forge", "https://other.example.test"), default);
        await fixture.ProjectService().CreateAsync(new CreateProject(deactivated.Id, "x", "y", "Y", "https://other.example.test/x/y.git", null, null, true), default);
        await fixture.SourceService().DeactivateAsync(deactivated, default);
        var waiting = await fixture.SourceService().CreateAsync(NewSource("Waiting", "https://forge.example.test:8443"), default);
        waiting.ClearCredential();
        forge.Open["acme/api"] = [ScriptedForge.Pr(1)];

        var results = await poll.PollAllAsync(default);

        Assert.Equal(source.Id, Assert.Single(results).SourceId);
        Assert.DoesNotContain(forge.Calls, static c => c.Contains("repo1", StringComparison.Ordinal) || c.Contains("x/y", StringComparison.Ordinal));
        Assert.Equal(PollStatus.Never, notFollowed.LastPollStatus);
        Assert.Equal(PollStatus.Ok, project.LastPollStatus);
    }

    [Fact]
    [Trait("requirement", "S1")]
    public async Task A_credential_that_cannot_be_read_is_unauthorised_and_the_host_is_not_called()
    {
        var (fixture, forge, poll, source, _) = await StartAsync();
        source.Password = "damaged";

        var result = Assert.Single(await poll.PollAllAsync(default));

        Assert.Equal(CodeHostFailures.Unauthorised, result.Failure);
        Assert.Empty(forge.Calls);
        Assert.Equal(PollStatus.Failed, source.LastPollStatus);
        Assert.DoesNotContain("damaged", source.LastPollError, StringComparison.Ordinal);
        Assert.Empty(fixture.PullRequests);
    }

    [Fact]
    [Trait("requirement", "R3")]
    public async Task A_run_that_loses_a_race_applies_nothing_and_leaves_the_project_to_the_next_poll()
    {
        var (fixture, forge, _, source, _) = await StartAsync();
        forge.Open["acme/api"] = [ScriptedForge.Pr(1)];
        // The first commit of a poll marks the source as started; the second is the project's apply, which loses.
        fixture.Unit.ThrowConcurrencyOnce = false;
        var losing = new LosingUnit(fixture.Unit, 2);
        var service = fixture.PollService(forge, losing);

        var result = Assert.Single(await service.PollAllAsync(default));

        Assert.Equal((0, 0, 1), (result.ProjectsPolled, result.ProjectsFailed, result.ProjectsSkipped));
        Assert.Equal(PollStatus.Ok, source.LastPollStatus); // a lost race is not a failure
    }

    [Fact]
    [Trait("requirement", "R4")]
    public async Task A_source_whose_start_loses_a_race_is_skipped_by_the_schedule_and_the_next_source_is_polled()
    {
        var (fixture, forge, _, first, _) = await StartAsync();
        var second = await fixture.SourceService().CreateAsync(NewSource("Other forge", "https://other.example.test"), default);
        await fixture.ProjectService().CreateAsync(new CreateProject(second.Id, "ops", "tools", "Tools", "https://other.example.test/scm/ops/tools.git", null, null, true), default);
        forge.Open["ops/tools"] = [ScriptedForge.Pr(7, repo: "ops/tools")];
        var service = fixture.PollService(forge, new LosingUnit(fixture.Unit, 1)); // the very first commit: the start of the first source

        var results = await service.PollAllAsync(default);

        Assert.Equal(second.Id, Assert.Single(results).SourceId);
        Assert.Equal(7, fixture.PullRequests.Single().Number);
        Assert.Equal(PollStatus.Never, first.LastPollStatus);
    }

    [Fact]
    [Trait("requirement", "R4")]
    public async Task A_write_that_loses_a_race_after_the_read_does_not_stop_the_poll_of_the_next_source()
    {
        var (fixture, forge, _, first, _) = await StartAsync();
        var second = await fixture.SourceService().CreateAsync(NewSource("Other forge", "https://other.example.test"), default);
        await fixture.ProjectService().CreateAsync(new CreateProject(second.Id, "ops", "tools", "Tools", "https://other.example.test/scm/ops/tools.git", null, null, true), default);
        forge.Open["ops/tools"] = [ScriptedForge.Pr(7, repo: "ops/tools")];
        var service = fixture.PollService(forge, new LosingUnit(fixture.Unit, 3)); // start (1), the project's apply (2), the finish of the first source (3)

        var results = await service.PollAllAsync(default);

        Assert.Equal(2, results.Count);
        Assert.Equal(CodeHostFailures.Failed, results[0].Failure);
        Assert.Equal(first.Id, results[0].SourceId);
        Assert.Equal(PollStatus.Ok, second.LastPollStatus);
        Assert.Equal(7, fixture.PullRequests.Single(static p => p.Number == 7).Number);
    }

    [Fact]
    [Trait("requirement", "H7")]
    public async Task A_project_that_alone_needs_more_requests_than_a_poll_may_make_is_marked_so_that_the_others_are_reached()
    {
        var (fixture, forge, poll, source, big) = await StartAsync(projects: 2);
        var small = fixture.Projects.Single(static p => p.RepoKey == "repo1");
        fixture.Configuration.MaxRequests = 3;
        forge.PageSize = 1;
        forge.Open["acme/api"] = [.. Enumerable.Range(1, 3).Select(n => ScriptedForge.Pr(n))]; // its repository, its default branch and three pages: five requests

        var first = Assert.Single(await poll.PollAllAsync(default));

        Assert.Equal(1, first.ProjectsFailed);
        Assert.Equal((PollStatus.Failed, Fixture.Start), (big.LastPollStatus, big.LastPolledAt));
        Assert.Equal(PollErrors.OverBudget, big.LastPollError);
        Assert.Empty(fixture.PullRequests); // nothing partial
        Assert.Equal(PollStatus.Ok, source.LastPollStatus); // a limit of ours is not a failure of the host

        fixture.Time.Now += TimeSpan.FromMinutes(2);
        var second = Assert.Single(await poll.PollAllAsync(default));
        Assert.Equal(1, second.ProjectsPolled);
        Assert.Equal(PollStatus.Ok, small.LastPollStatus); // it was reached, because the big one went to the back
    }

    [Fact]
    [Trait("requirement", "R7")]
    public async Task A_refresh_within_ten_seconds_of_the_last_poll_is_refused_and_one_after_it_is_not()
    {
        var (fixture, forge, poll, source, project) = await StartAsync();
        forge.Open["acme/api"] = [ScriptedForge.Pr(1)];
        await poll.PollSourceAsync(source.Id, throttle: false, onlyProject: null, default); // the schedule

        fixture.Time.Now += TimeSpan.FromSeconds(9);
        var tooSoon = await Assert.ThrowsAsync<EolentException>(() => poll.PollSourceAsync(source.Id, throttle: true, project.Id, default));
        Assert.Equal(("Sources.Refresh.TooSoon", 429), (tooSoon.Code, tooSoon.Status));
        Assert.Equal(Fixture.Start, source.LastPolledAt); // a refused refresh does not move the clock

        fixture.Time.Now += TimeSpan.FromSeconds(2);
        var refreshed = await poll.PollSourceAsync(source.Id, throttle: true, project.Id, default);
        Assert.Equal(1, refreshed!.ProjectsPolled);
        Assert.Equal(fixture.Time.Now, source.LastPolledAt);

        // a refresh counts as a poll of the source: the schedule's next poll is not refused, a second refresh is
        await Assert.ThrowsAsync<EolentException>(() => poll.PollSourceAsync(source.Id, throttle: true, onlyProject: null, default));
        Assert.NotNull(await poll.PollSourceAsync(source.Id, throttle: false, onlyProject: null, default));
    }

    [Fact]
    [Trait("requirement", "S5")]
    public async Task A_refresh_of_one_project_does_not_clear_the_failures_recorded_on_the_source()
    {
        var (fixture, forge, poll, source, project) = await StartAsync(projects: 2);
        forge.Failures["acme/repo1"] = new CodeHostException(CodeHostFailures.NotFound);
        await poll.PollAllAsync(default); // the second project fails: the source shows it
        Assert.Equal((PollStatus.Failed, 1), (source.LastPollStatus, source.ConsecutiveFailures));
        fixture.Time.Now += TimeSpan.FromMinutes(1);

        var refreshed = await poll.PollSourceAsync(source.Id, throttle: true, project.Id, default); // the healthy one is refreshed

        Assert.Equal(1, refreshed!.ProjectsPolled);
        Assert.Equal((PollStatus.Failed, 1), (source.LastPollStatus, source.ConsecutiveFailures)); // it checked one project, not the source
        Assert.Equal(fixture.Time.Now, source.LastPolledAt); // but it counts as a poll for the ten seconds (PRD R7)
    }

    [Fact]
    [Trait("requirement", "R7")]
    public async Task A_refresh_of_one_project_polls_only_that_project_and_a_source_that_cannot_be_polled_answers_nothing()
    {
        var (fixture, forge, poll, source, project) = await StartAsync(projects: 2);
        var result = await poll.PollSourceAsync(source.Id, throttle: true, project.Id, default);
        Assert.Equal(1, result!.ProjectsPolled);
        Assert.DoesNotContain(forge.Calls, static c => c.Contains("repo1", StringComparison.Ordinal));

        await fixture.SourceService().DeactivateAsync(source, default);
        Assert.Null(await poll.PollSourceAsync(source.Id, throttle: false, onlyProject: null, default));
    }

    [Fact]
    [Trait("requirement", "R1")]
    public async Task The_job_runs_the_poll_of_every_source_and_does_not_throw_for_a_host_that_is_down()
    {
        var (_, forge, poll, source, _) = await StartAsync();
        forge.Failures["*"] = new CodeHostException(CodeHostFailures.Unreachable);
        var job = new PollJob(poll, NullLogger<PollJob>.Instance);

        await job.RunAsync(new Eolent.Kernel.Jobs.JobContext(PollJob.Name, Guid.NewGuid(), Guid.NewGuid(), DateTimeOffset.UtcNow, Eolent.Kernel.Jobs.JobTrigger.Schedule, 1, 3), default);

        Assert.Equal(PollStatus.Failed, source.LastPollStatus);
        Assert.Equal(2, forge.Calls.Count + 1); // one failing request, and the run did not throw
    }

    [Fact]
    [Trait("requirement", "K3")]
    public async Task A_branch_lookup_asks_the_host_now_and_names_each_way_it_can_end()
    {
        var (fixture, forge, _, source, project) = await StartAsync();
        forge.Branches["main"] = "abc123";
        var lookup = new CodeHostService(new SourceStore(fixture.Sources), new ProjectStore(fixture.Projects), forge, new RecordSecret(fixture.Protector, NullLogger<RecordSecret>.Instance), fixture.Unit, fixture.Time);

        Assert.Equal(new BranchHeadResult(BranchLookupOutcome.Found, "abc123"), await lookup.GetHeadAsync(project.Id, "main", default));
        Assert.Equal(BranchLookupOutcome.BranchNotFound, (await lookup.GetHeadAsync(project.Id, "nope", default)).Outcome);
        Assert.Equal(BranchLookupOutcome.ProjectNotFound, (await lookup.GetHeadAsync(Guid.NewGuid(), "main", default)).Outcome);
        Assert.Equal(BranchLookupOutcome.ProjectNotFound, (await lookup.GetHeadAsync(project.Id, " ", default)).Outcome);

        forge.Failures["*"] = new CodeHostException(CodeHostFailures.Unreachable);
        Assert.Equal(new BranchHeadResult(BranchLookupOutcome.HostFailed, null, "unreachable"), await lookup.GetHeadAsync(project.Id, "main", default));

        await fixture.SourceService().DeactivateAsync(source, default);
        forge.Failures.Clear();
        Assert.Equal(BranchLookupOutcome.ProjectNotFound, (await lookup.GetHeadAsync(project.Id, "main", default)).Outcome); // a deactivated source is not asked
    }
}

/// <summary>A unit of work whose commits with the given numbers (counted from 1) lose a race; the others succeed. A poll commits the start of a source, each project's apply, its failures and the finish.</summary>
internal sealed class LosingUnit(FakeUnit inner, params int[] losing) : Eolent.Kernel.Persistence.IUnitOfWork
{
    private int _calls;

    public Task CommitAsync(CancellationToken cancellationToken)
        => losing.Contains(++_calls) ? throw new ConcurrencyConflictException("lost the race", new InvalidOperationException()) : inner.CommitAsync(cancellationToken);
}
