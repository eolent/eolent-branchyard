using System;
using Branchyard.Sources.Application;
using Branchyard.Sources.Domain;

namespace Branchyard.Sources.Tests;

/// <summary>The state changes and rules that need no database: sources (S4, S6, section 5), projects (P3, P4), pull requests (R2, R3, R5, section 5) and the address (S1, S6, H8).</summary>
public sealed class DomainTests
{
    private static readonly DateTimeOffset Now = new(2026, 12, 11, 10, 0, 0, TimeSpan.Zero);

    private static Source Active() => new() { Id = Guid.NewGuid(), Status = SourceStatus.Active, Password = "protected", Username = "ci", BaseUrl = "https://forge.example.test" };

    [Fact]
    [Trait("requirement", "S6")]
    public void Clearing_the_credential_of_an_active_source_makes_it_need_one()
    {
        var source = Active();
        source.ClearCredential();
        Assert.Null(source.Password);
        Assert.Null(source.CredentialSetAt);
        Assert.Equal(SourceStatus.NeedsCredential, source.Status);
        Assert.False(source.IsPollable);
    }

    [Fact]
    [Trait("requirement", "S6")]
    public void Clearing_the_credential_of_a_deactivated_source_leaves_it_deactivated()
    {
        var source = Active();
        source.Deactivate();
        source.ClearCredential();
        Assert.Equal(SourceStatus.Deactivated, source.Status);
        Assert.Null(source.Password);
    }

    [Fact]
    [Trait("requirement", "S4")]
    public void A_deactivated_source_with_a_credential_reactivates_to_active()
    {
        var source = Active();
        source.Deactivate();
        source.Reactivate();
        Assert.Equal(SourceStatus.Active, source.Status);
        Assert.True(source.IsPollable);
    }

    [Fact]
    [Trait("requirement", "S4")]
    public void A_deactivated_source_without_a_credential_never_reactivates_to_active()
    {
        var source = Active();
        source.ClearCredential();
        source.Deactivate();
        source.Reactivate();
        Assert.Equal(SourceStatus.NeedsCredential, source.Status);
    }

    [Fact]
    [Trait("requirement", "S4")]
    public void Entering_a_credential_activates_a_source_that_needed_one_but_not_a_deactivated_one()
    {
        var waiting = Active();
        waiting.ClearCredential();
        waiting.SetCredential("new", Now);
        Assert.Equal(SourceStatus.Active, waiting.Status);
        Assert.Equal(Now, waiting.CredentialSetAt);

        var off = Active();
        off.Deactivate();
        off.SetCredential("new", Now);
        Assert.Equal(SourceStatus.Deactivated, off.Status);
    }

    [Fact]
    [Trait("requirement", "P4")]
    public void A_deactivated_project_is_not_followed_and_cannot_be_followed()
    {
        var project = new Project { Status = ProjectStatus.Active, IsFollowed = true };
        project.Deactivate();
        Assert.False(project.IsFollowed);
        Assert.Throws<InvalidOperationException>(() => project.SetFollowed(true));
        project.Reactivate();
        Assert.False(project.IsFollowed);
        project.SetFollowed(true);
        Assert.True(project.IsFollowed);
    }

    [Theory]
    [Trait("requirement", "R5")]
    [InlineData("acme/api", "acme/api", false)]
    [InlineData("acme/api", "ACME/Api", false)]
    [InlineData("acme/api", "someone/api", true)]
    [InlineData("acme/api", null, true)]
    [InlineData("acme/api", "  ", true)]
    public void A_pull_request_is_from_a_fork_when_its_source_repository_differs_or_is_unknown(string project, string? from, bool fork)
        => Assert.Equal(fork, PullRequest.IsFork(project, from));

    private static ObservedPullRequest Seen(string commit = "c1", string title = "Add a thing", string? from = "acme/api")
        => new(7, title, "A. Author", "feature/thing", "main", commit, from, "https://forge.example.test/pr/7", Now, Now);

    [Fact]
    [Trait("requirement", "R2")]
    public void A_pull_request_seen_for_the_first_time_is_open_and_marked_by_where_it_comes_from()
    {
        var pr = PullRequest.FirstSeen(Guid.NewGuid(), Guid.NewGuid(), "acme/api", Seen(from: null), Now);
        Assert.Equal(PullRequestState.Open, pr.State);
        Assert.Null(pr.ClosedAt);
        Assert.True(pr.IsFromFork);
        Assert.Equal(Now, pr.FirstSeenAt);
    }

    [Fact]
    [Trait("requirement", "R3")]
    [Trait("requirement", "R2")]
    public void Seeing_the_same_pull_request_again_changes_nothing_and_a_new_head_commit_is_an_update()
    {
        var pr = PullRequest.FirstSeen(Guid.NewGuid(), Guid.NewGuid(), "acme/api", Seen(), Now);
        var later = Now.AddMinutes(2);
        Assert.Equal(PullRequestChange.None, pr.Observe("acme/api", Seen(), later));
        Assert.Equal(later, pr.LastSeenAt);
        Assert.Equal(Now, pr.UpdatedAt);
        Assert.Equal(PullRequestChange.Updated, pr.Observe("acme/api", Seen(commit: "c2"), later));
        Assert.Equal("c2", pr.HeadCommit);
        Assert.Equal(PullRequestChange.Updated, pr.Observe("acme/api", Seen(commit: "c2", title: "Renamed"), later));
        Assert.Equal("Renamed", pr.Title);
    }

    [Fact]
    [Trait("requirement", "R9")]
    [Trait("requirement", "R2")]
    public void A_change_of_the_draft_flag_alone_is_an_update_and_unknown_is_kept_apart_from_no()
    {
        var pr = PullRequest.FirstSeen(Guid.NewGuid(), Guid.NewGuid(), "acme/api", Seen() with { IsDraft = true }, Now);
        Assert.True(pr.IsDraft);
        Assert.Equal(PullRequestChange.Updated, pr.Observe("acme/api", Seen() with { IsDraft = false }, Now.AddMinutes(2)));
        Assert.False(pr.IsDraft);
        Assert.Equal(PullRequestChange.None, pr.Observe("acme/api", Seen() with { IsDraft = false }, Now.AddMinutes(4)));
        Assert.Equal(PullRequestChange.Updated, pr.Observe("acme/api", Seen(), Now.AddMinutes(6)));
        Assert.Null(pr.IsDraft);
    }

    [Theory]
    [Trait("requirement", "R2")]
    [InlineData(PullRequestState.Merged, PullRequestState.Merged)]
    [InlineData(PullRequestState.Declined, PullRequestState.Declined)]
    [InlineData("anything else", PullRequestState.Gone)]
    [InlineData(PullRequestState.Open, PullRequestState.Gone)]
    public void An_open_pull_request_that_is_no_longer_listed_takes_the_reported_state_or_gone(string reported, string expected)
    {
        var pr = PullRequest.FirstSeen(Guid.NewGuid(), Guid.NewGuid(), "acme/api", Seen(), Now);
        Assert.Equal(PullRequestChange.Closed, pr.Close(reported, Now.AddHours(1)));
        Assert.Equal(expected, pr.State);
        Assert.Equal(Now.AddHours(1), pr.ClosedAt);
    }

    [Fact]
    [Trait("requirement", "R2")]
    public void A_closed_pull_request_is_not_closed_again()
    {
        var pr = PullRequest.FirstSeen(Guid.NewGuid(), Guid.NewGuid(), "acme/api", Seen(), Now);
        pr.Close(PullRequestState.Merged, Now);
        Assert.Equal(PullRequestChange.None, pr.Close(PullRequestState.Declined, Now.AddHours(1)));
        Assert.Equal(PullRequestState.Merged, pr.State);
    }

    [Theory]
    [Trait("requirement", "R2")]
    [InlineData(PullRequestState.Merged)]
    [InlineData(PullRequestState.Declined)]
    [InlineData(PullRequestState.Gone)]
    public void A_pull_request_that_the_host_lists_as_open_again_returns_to_open_from_every_closed_state(string closedState)
    {
        var pr = PullRequest.FirstSeen(Guid.NewGuid(), Guid.NewGuid(), "acme/api", Seen(), Now);
        pr.Close(closedState, Now.AddHours(1));
        Assert.Equal(PullRequestChange.Updated, pr.Observe("acme/api", Seen(), Now.AddHours(2)));
        Assert.Equal(PullRequestState.Open, pr.State);
        Assert.Null(pr.ClosedAt);
    }

    [Theory]
    [Trait("requirement", "S1")]
    [InlineData("https://forge.example.test", false, "forge.example.test", null)]
    [InlineData("https://forge.example.test/", false, "forge.example.test", null)]
    [InlineData("https://FORGE.example.test:7990/stash", false, "forge.example.test", null)]
    [InlineData("http://forge.example.test", false, "forge.example.test", SourceAddressPolicy.Codes.NotHttps)]
    [InlineData("http://forge.example.test", true, "forge.example.test", null)]
    [InlineData("forge.example.test", false, "forge.example.test", SourceAddressPolicy.Codes.Invalid)]
    [InlineData("https://user:secret@forge.example.test", false, "forge.example.test", SourceAddressPolicy.Codes.Invalid)]
    [InlineData("https://forge.example.test/?token=1", false, "forge.example.test", SourceAddressPolicy.Codes.Invalid)]
    [InlineData("ftp://forge.example.test", false, "forge.example.test", SourceAddressPolicy.Codes.Invalid)]
    public void The_address_must_be_an_absolute_https_address_without_credentials(string address, bool allowHttp, string allowed, string? expected)
        => Assert.Equal(expected, SourceAddressPolicy.Check(address, allowHttp, [allowed]));

    [Fact]
    [Trait("requirement", "S6")]
    [Trait("requirement", "H8")]
    public void A_host_outside_the_list_is_refused_and_an_empty_list_refuses_every_address()
    {
        Assert.Equal(SourceAddressPolicy.Codes.HostNotAllowed, SourceAddressPolicy.Check("https://other.example.test", false, ["forge.example.test"]));
        Assert.Equal(SourceAddressPolicy.Codes.NoAllowedHosts, SourceAddressPolicy.Check("https://forge.example.test", false, []));
        Assert.Equal(SourceAddressPolicy.Codes.HostNotAllowed, SourceAddressPolicy.Check("https://sub.forge.example.test", false, ["forge.example.test"]));
    }

    [Fact]
    [Trait("requirement", "S6")]
    public void The_list_of_allowed_host_names_is_split_and_lower_cased()
        => Assert.Equal(["a.test", "b.test", "c.test"], SourcesSettings.ParseHostNames(" A.test, b.test;c.TEST  a.test "));

    [Theory]
    [Trait("requirement", "S2")]
    [InlineData("  Main Forge ", "main forge")]
    [InlineData("https://Forge.Example.test/", "https://forge.example.test")]
    public void Comparison_keys_are_trimmed_lower_case_without_a_trailing_slash(string text, string key)
        => Assert.Equal(key, ComparisonKey.Of(text));
}
