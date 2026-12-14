using System;
using System.Linq;
using System.Threading.Tasks;
using Branchyard.Sources.Application;
using Branchyard.Sources.Contracts;
using Branchyard.Sources.Domain;
using Eolent.Kernel.Errors;

namespace Branchyard.Sources.Tests;

/// <summary>The use cases over stores that are lists in memory: the PRD rules that need no database and no HTTP.</summary>
public sealed class ServiceTests
{
    private static CreateSource NewSource(string name = "Main forge", string url = "https://forge.example.test", string user = "ci", string password = "s3cret-value")
        => new(null, name, url, null, user, password);

    private static async Task<ValidationItem> RefusedAsync(Task task)
    {
        var failure = await Assert.ThrowsAsync<EolentValidationException>(() => task);
        return failure.Items[0];
    }

    [Fact]
    [Trait("requirement", "S1")]
    public async Task The_credential_is_stored_protected_under_the_purpose_of_its_record_and_never_in_the_clear()
    {
        var fixture = new Fixture();
        var source = await fixture.SourceService().CreateAsync(NewSource(), default);
        Assert.NotEqual("s3cret-value", source.Password);
        Assert.DoesNotContain("s3cret-value", source.Password, StringComparison.Ordinal);
        Assert.Contains(source.Id.ToString(), source.Password, StringComparison.OrdinalIgnoreCase); // the record's id is in the purpose (ADR 0026)
        Assert.Equal(SourceStatus.Active, source.Status);
        Assert.Equal(Fixture.Start, source.CredentialSetAt);
    }

    [Fact]
    [Trait("requirement", "S1")]
    public async Task A_request_never_prints_its_password()
    {
        Assert.DoesNotContain("s3cret-value", NewSource().ToString(), StringComparison.Ordinal);
        Assert.DoesNotContain("s3cret-value", new UpdateSource { Password = "s3cret-value" }.ToString(), StringComparison.Ordinal);
        await Task.CompletedTask;
    }

    [Theory]
    [Trait("requirement", "S1")]
    [InlineData("")]
    [InlineData("  ")]
    public async Task A_source_needs_a_user_name_and_a_password(string blank)
    {
        var service = new Fixture().SourceService();
        await Assert.ThrowsAsync<EolentValidationException>(() => service.CreateAsync(NewSource(user: blank), default));
        await Assert.ThrowsAsync<EolentValidationException>(() => service.CreateAsync(NewSource(password: blank), default));
    }

    [Theory]
    [Trait("requirement", "S2")]
    [InlineData("   ")]
    [InlineData("\t")]
    public async Task A_name_of_only_whitespace_is_refused_when_creating_and_when_changing_a_source_and_a_project(string blank)
    {
        var (fixture, source) = await WithSourceAsync();
        var sources = fixture.SourceService();
        await Assert.ThrowsAsync<EolentValidationException>(() => sources.CreateAsync(NewSource(name: blank, url: "https://other.example.test"), default));
        await Assert.ThrowsAsync<EolentValidationException>(() => sources.UpdateAsync(source, new UpdateSource { Name = blank }, default));
        Assert.Equal("Main forge", source.Name);
        var projects = fixture.ProjectService();
        await Assert.ThrowsAsync<EolentValidationException>(() => projects.CreateAsync(new CreateProject(source.Id, "acme", "api", blank, "https://forge.example.test/a.git", null, null, null), default));
        await Assert.ThrowsAsync<EolentValidationException>(() => projects.CreateAsync(new CreateProject(source.Id, blank, "api", "API", "https://forge.example.test/a.git", null, null, null), default));
        Assert.Single(fixture.Sources);
        Assert.Empty(fixture.Projects);
    }

    [Fact]
    [Trait("requirement", "S6")]
    public async Task With_no_allowed_host_names_no_source_can_be_created()
    {
        var fixture = new Fixture();
        fixture.Configuration.Rules = new SourceAddressRules(false, []);
        var item = await RefusedAsync(fixture.SourceService().CreateAsync(NewSource(), default));
        Assert.Equal(SourceAddressPolicy.Codes.NoAllowedHosts, item.Code);
        Assert.Empty(fixture.Sources);
    }

    [Fact]
    [Trait("requirement", "S6")]
    [Trait("requirement", "H8")]
    public async Task A_host_outside_the_list_and_an_http_address_are_refused()
    {
        var service = new Fixture().SourceService();
        Assert.Equal(SourceAddressPolicy.Codes.HostNotAllowed, (await RefusedAsync(service.CreateAsync(NewSource(url: "https://elsewhere.example.test"), default))).Code);
        Assert.Equal(SourceAddressPolicy.Codes.NotHttps, (await RefusedAsync(service.CreateAsync(NewSource(url: "http://forge.example.test"), default))).Code);
    }

    [Fact]
    [Trait("requirement", "S2")]
    public async Task The_name_and_the_kind_with_the_address_are_unique_without_regard_to_case()
    {
        var fixture = new Fixture();
        var service = fixture.SourceService();
        var first = await service.CreateAsync(NewSource(), default);
        var sameName = await RefusedAsync(service.CreateAsync(NewSource(name: "  MAIN FORGE ", url: "https://forge.example.test:8443"), default));
        Assert.Equal("Sources.Source.NameExists", sameName.Code);
        Assert.Equal(first.Id, sameName.Arguments!["existingId"]);
        fixture.Configuration.Rules = new SourceAddressRules(false, ["forge.example.test"]);
        var sameAddress = await RefusedAsync(service.CreateAsync(NewSource(name: "Other", url: "HTTPS://Forge.Example.Test/"), default));
        Assert.Equal("Sources.Source.AddressExists", sameAddress.Code);
    }

    [Fact]
    [Trait("requirement", "S2")]
    public async Task A_duplicate_that_gets_past_the_check_is_refused_by_the_database_and_answered_as_a_validation_error()
    {
        var fixture = new Fixture();
        fixture.Unit.ThrowUniqueViolation = true;
        var item = await RefusedAsync(fixture.SourceService().CreateAsync(NewSource(), default));
        Assert.Equal("Sources.Source.Duplicate", item.Code);
    }

    [Theory]
    [Trait("requirement", "S6")]
    [InlineData("baseUrl")]
    [InlineData("username")]
    public async Task Changing_the_address_or_the_user_name_clears_the_credential_and_the_source_needs_one(string property)
    {
        var fixture = new Fixture();
        fixture.Configuration.Rules = new SourceAddressRules(false, ["forge.example.test", "new.example.test"]);
        var service = fixture.SourceService();
        var source = await service.CreateAsync(NewSource(), default);
        var change = property == "baseUrl" ? new UpdateSource { BaseUrl = "https://new.example.test" } : new UpdateSource { Username = "someone-else" };
        await service.UpdateAsync(source, change, default);
        Assert.Null(source.Password);
        Assert.Equal(SourceStatus.NeedsCredential, source.Status);
        Assert.False(source.IsPollable);
    }

    [Fact]
    [Trait("requirement", "S6")]
    public async Task A_new_address_and_a_new_password_in_one_change_keep_the_source_active_under_the_new_credential()
    {
        var fixture = new Fixture();
        fixture.Configuration.Rules = new SourceAddressRules(false, ["forge.example.test", "new.example.test"]);
        var service = fixture.SourceService();
        var source = await service.CreateAsync(NewSource(), default);
        await service.UpdateAsync(source, new UpdateSource { BaseUrl = "https://new.example.test", Password = "another" }, default);
        Assert.Equal(SourceStatus.Active, source.Status);
        Assert.Equal("https://new.example.test", source.BaseUrl);
        Assert.True(fixture.Protector.TryUnprotect(SourceSecrets.Password.PurposeFor(source.Id), source.Password!, out var plain, out _));
        Assert.Equal("another", plain);
    }

    [Fact]
    [Trait("requirement", "S6")]
    public async Task A_refused_change_leaves_the_source_as_it_was()
    {
        var fixture = new Fixture();
        var service = fixture.SourceService();
        var source = await service.CreateAsync(NewSource(), default);
        var before = (source.BaseUrl, source.Password, source.Status);
        await RefusedAsync(service.UpdateAsync(source, new UpdateSource { BaseUrl = "https://elsewhere.example.test" }, default));
        Assert.Equal(before, (source.BaseUrl, source.Password, source.Status));
    }

    [Fact]
    [Trait("requirement", "S6")]
    public async Task Renaming_a_source_keeps_its_credential()
    {
        var fixture = new Fixture();
        var service = fixture.SourceService();
        var source = await service.CreateAsync(NewSource(), default);
        var protectedText = source.Password;
        await service.UpdateAsync(source, new UpdateSource { Name = "Renamed" }, default);
        Assert.Equal(protectedText, source.Password);
        Assert.Equal("renamed", source.NameKey);
        Assert.Equal(SourceStatus.Active, source.Status);
    }

    [Theory]
    [Trait("requirement", "S6")]
    [InlineData("name")]
    [InlineData("baseUrl")]
    [InlineData("username")]
    [InlineData("password")]
    public async Task A_required_property_cannot_be_cleared_by_a_patch(string property)
    {
        var fixture = new Fixture();
        var service = fixture.SourceService();
        var source = await service.CreateAsync(NewSource(), default);
        await Assert.ThrowsAsync<EolentValidationException>(() => service.UpdateAsync(source, new UpdateSource { Cleared = new System.Collections.Generic.HashSet<string> { property } }, default));
    }

    [Fact]
    [Trait("requirement", "S4")]
    public async Task Deactivating_and_reactivating_a_source_follow_the_lifecycle_and_publish_once_each()
    {
        var fixture = new Fixture();
        var service = fixture.SourceService();
        var source = await service.CreateAsync(NewSource(), default);
        fixture.Outbox.Clear();
        await service.DeactivateAsync(source, default);
        await service.DeactivateAsync(source, default);
        Assert.Equal(SourceStatus.Deactivated, source.Status);
        await service.ReactivateAsync(source, default);
        await service.ReactivateAsync(source, default);
        Assert.Equal(SourceStatus.Active, source.Status);
        Assert.Equal([SourcesEvents.SourceDeactivated, SourcesEvents.SourceReactivated], fixture.Outbox.Pending.Select(static e => e.Type));
    }

    [Fact]
    [Trait("requirement", "S1")]
    [Trait("requirement", "R8")]
    public async Task Events_carry_ids_and_never_a_credential_a_name_or_a_title()
    {
        var fixture = new Fixture();
        var source = await fixture.SourceService().CreateAsync(NewSource(), default);
        var project = await fixture.ProjectService().CreateAsync(new CreateProject(source.Id, "ACME", "Api", "The API", "https://forge.example.test/scm/acme/api.git", null, null, true), default);
        foreach (var envelope in fixture.Outbox.Pending)
        {
            var json = envelope.Data.GetRawText();
            Assert.DoesNotContain("s3cret-value", json, StringComparison.Ordinal);
            Assert.DoesNotContain("Main forge", json, StringComparison.Ordinal);
            Assert.DoesNotContain("The API", json, StringComparison.Ordinal);
            Assert.DoesNotContain("password", json, StringComparison.OrdinalIgnoreCase);
        }

        Assert.Equal([SourcesEvents.SourceCreated, SourcesEvents.ProjectCreated], fixture.Outbox.Pending.Select(static e => e.Type));
        Assert.Equal(project.Id, fixture.Outbox.Pending[1].Data.GetProperty("projectId").GetGuid());
    }

    [Fact]
    [Trait("requirement", "R8")]
    public void The_data_of_a_pull_request_event_has_no_title_and_no_author()
    {
        var names = typeof(PullRequestEventData).GetProperties().Select(static p => p.Name).ToArray();
        Assert.Equal(["PullRequestId", "ProjectId", "Number", "HeadCommit", "IsDraft"], names);
    }

    private static async Task<(Fixture Fixture, Source Source)> WithSourceAsync()
    {
        var fixture = new Fixture();
        return (fixture, await fixture.SourceService().CreateAsync(NewSource(), default));
    }

    [Fact]
    [Trait("requirement", "P1")]
    public async Task A_repository_is_added_once_per_source_whatever_the_case_of_its_keys_and_its_name()
    {
        var (fixture, source) = await WithSourceAsync();
        var service = fixture.ProjectService();
        var project = await service.CreateAsync(new CreateProject(source.Id, " ACME ", "Api", "The API", "https://forge.example.test/scm/acme/api.git", null, "main", null), default);
        Assert.Equal(("acme", "api"), (project.HostKey, project.RepoKey));
        Assert.True(project.IsFollowed);
        var again = await RefusedAsync(service.CreateAsync(new CreateProject(source.Id, "acme", "API", "Another name", "https://forge.example.test/scm/acme/api.git", null, null, null), default));
        Assert.Equal("Sources.Project.Exists", again.Code);
    }

    [Fact]
    [Trait("requirement", "P1")]
    public async Task A_project_needs_an_existing_source()
    {
        var item = await RefusedAsync(new Fixture().ProjectService().CreateAsync(new CreateProject(Guid.NewGuid(), "acme", "api", "x", "https://forge.example.test/a.git", null, null, null), default));
        Assert.Equal("Sources.Project.SourceNotFound", item.Code);
    }

    [Theory]
    [Trait("requirement", "S1")]
    [Trait("requirement", "H8")]
    [InlineData("https://elsewhere.example.test/scm/acme/api.git", SourceAddressPolicy.Codes.HostNotAllowed)]
    [InlineData("https://ci:secret@forge.example.test/scm/acme/api.git", SourceAddressPolicy.Codes.Invalid)]
    [InlineData("http://forge.example.test/scm/acme/api.git", SourceAddressPolicy.Codes.NotHttps)]
    [InlineData("ssh://git@forge.example.test/acme/api.git", SourceAddressPolicy.Codes.Invalid)]
    [InlineData("/scm/acme/api.git", SourceAddressPolicy.Codes.Invalid)]
    public async Task The_clone_address_of_a_project_follows_the_rules_of_a_source_address(string cloneUrl, string code)
    {
        var (fixture, source) = await WithSourceAsync();
        var item = await RefusedAsync(fixture.ProjectService().CreateAsync(new CreateProject(source.Id, "acme", "api", "API", cloneUrl, null, null, null), default));
        Assert.Equal((code, "/cloneUrl"), (item.Code, item.BodyPath));
        Assert.Empty(fixture.Projects);
    }

    [Theory]
    [Trait("requirement", "S1")]
    [InlineData("javascript:alert(1)")]
    [InlineData("https://ci:secret@forge.example.test/projects/acme")]
    [InlineData("https://elsewhere.example.test/projects/acme")]
    public async Task The_web_address_of_a_project_is_checked_too_and_may_be_left_out(string webUrl)
    {
        var (fixture, source) = await WithSourceAsync();
        var projects = fixture.ProjectService();
        var item = await RefusedAsync(projects.CreateAsync(new CreateProject(source.Id, "acme", "api", "API", "https://forge.example.test/scm/acme/api.git", webUrl, null, null), default));
        Assert.Equal("/webUrl", item.BodyPath);
        var ok = await projects.CreateAsync(new CreateProject(source.Id, "acme", "api", "API", "https://forge.example.test/scm/acme/api.git", "  ", null, null), default);
        Assert.Null(ok.WebUrl);
    }

    [Fact]
    [Trait("requirement", "P3")]
    [Trait("requirement", "P4")]
    public async Task A_project_can_be_followed_and_unfollowed_but_not_followed_while_deactivated()
    {
        var (fixture, source) = await WithSourceAsync();
        var service = fixture.ProjectService();
        var project = await service.CreateAsync(new CreateProject(source.Id, "acme", "api", "API", "https://forge.example.test/a.git", null, null, null), default);
        await service.UpdateAsync(project, new UpdateProject { IsFollowed = true }, default);
        Assert.True(project.IsFollowed);
        await service.DeactivateAsync(project, default);
        Assert.False(project.IsFollowed);
        Assert.Equal("Sources.Project.Deactivated", (await RefusedAsync(service.UpdateAsync(project, new UpdateProject { IsFollowed = true }, default))).Code);
        await service.ReactivateAsync(project, default);
        Assert.False(project.IsFollowed);
        await service.UpdateAsync(project, new UpdateProject { IsFollowed = true }, default);
        Assert.True(project.IsFollowed);
    }

    [Fact]
    [Trait("requirement", "K5")]
    public async Task A_key_that_matches_two_sources_is_ambiguous_until_the_source_is_named()
    {
        var (fixture, first) = await WithSourceAsync();
        fixture.Configuration.Rules = new SourceAddressRules(false, ["forge.example.test", "second.example.test"]);
        var second = await fixture.SourceService().CreateAsync(NewSource(name: "Second", url: "https://second.example.test"), default);
        var projects = fixture.ProjectService();
        await projects.CreateAsync(new CreateProject(first.Id, "acme", "api", "API", "https://forge.example.test/a.git", null, null, null), default);
        Assert.Equal(ProjectResolutionOutcome.Found, (await projects.ResolveByKeyAsync("ACME", "Api", null, default)).Outcome);
        await projects.CreateAsync(new CreateProject(second.Id, "acme", "api", "API", "https://second.example.test/a.git", null, null, null), default);

        var ambiguous = await projects.ResolveByKeyAsync("acme", "api", null, default);
        Assert.Equal(ProjectResolutionOutcome.Ambiguous, ambiguous.Outcome);
        Assert.Null(ambiguous.Project);

        var named = await projects.ResolveByKeyAsync("acme", "api", " SECOND ", default);
        Assert.Equal(ProjectResolutionOutcome.Found, named.Outcome);
        Assert.Equal(second.Id, named.Project!.SourceId);
        Assert.Equal(SourceKinds.BitbucketServer, named.Project.SourceKind);
        Assert.Equal(ProjectResolutionOutcome.NotFound, (await projects.ResolveByKeyAsync("acme", "missing", "second", default)).Outcome);
        Assert.Equal(ProjectResolutionOutcome.NotFound, (await projects.ResolveByKeyAsync("acme", "api", "no such source", default)).Outcome);
    }

    [Fact]
    [Trait("requirement", "K1")]
    [Trait("requirement", "K2")]
    public async Task A_pull_request_lookup_carries_what_a_consumer_snapshots_and_the_state_of_a_deactivated_project()
    {
        var (fixture, source) = await WithSourceAsync();
        var projects = fixture.ProjectService();
        var project = await projects.CreateAsync(new CreateProject(source.Id, "acme", "api", "The API", "https://forge.example.test/scm/acme/api.git", null, "main", true), default);
        var pr = PullRequest.FirstSeen(Guid.NewGuid(), project.Id, project.FullKey, new ObservedPullRequest(7, "Add a thing", "A", "feature/x", "main", "abc123", "acme/api", null, null, null), Fixture.Start);
        fixture.PullRequests.Add(pr);

        var info = await fixture.PullRequestService().GetAsync(pr.Id, default);
        Assert.Equal(new PullRequestInfo(pr.Id, project.Id, "The API", "https://forge.example.test/scm/acme/api.git", SourceKinds.BitbucketServer, 7, "Add a thing", "feature/x", "abc123", "open", false, "main", null), info);
        await projects.DeactivateAsync(project, default);
        Assert.Equal("deactivated", (await projects.GetAsync(project.Id, default))!.State);
        Assert.Null(await fixture.PullRequestService().GetAsync(Guid.NewGuid(), default));
    }

    [Fact]
    [Trait("requirement", "R6")]
    public async Task The_list_shows_open_pull_requests_unless_states_are_named_and_blank_values_filter_nothing()
    {
        var store = new PullRequestStore([]);
        var service = new PullRequestService(store, new ProjectStore([]), new SourceStore([]));
        await service.ListAsync(10, null, new PullRequestFilter(), default);
        Assert.Equal(["open"], store.LastFilter!.Filter.States);
        await service.ListAsync(10, null, new PullRequestFilter(States: []), default);
        Assert.Empty(store.LastFilter!.Filter.States!);
        await service.ListAsync(10, null, new PullRequestFilter(States: ["merged", " ", "declined"], Text: "   "), default);
        Assert.Equal(["merged", "declined"], store.LastFilter!.Filter.States);
        await service.ListAsync(10, null, new PullRequestFilter(States: [" ", string.Empty]), default);
        Assert.Equal(["open"], store.LastFilter!.Filter.States);
        Assert.Null(store.LastFilter.Filter.Text);
    }

    [Fact]
    [Trait("requirement", "K1")]
    public async Task A_blank_search_of_projects_finds_nothing_and_too_many_ids_are_refused()
    {
        var (fixture, _) = await WithSourceAsync();
        var projects = fixture.ProjectService();
        Assert.Empty(await projects.SearchAsync("  ", 10, default));
        await Assert.ThrowsAsync<ArgumentOutOfRangeException>(() => projects.GetManyAsync([.. Enumerable.Range(0, IProjectLookup.MaxItems + 1).Select(static _ => Guid.NewGuid())], default));
    }
}
