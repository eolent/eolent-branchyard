using System;
using System.Threading.Tasks;
using Branchyard.Sources.Application;
using Branchyard.Sources.Contracts;
using Branchyard.Sources.Domain;

namespace Branchyard.Sources.Tests;

/// <summary>The clone credential lookup (PRD K6), the one exception to PRD K4.</summary>
public sealed class CloneCredentialTests
{
    private static async Task<(Fixture Fixture, Source Source, Project Project)> StartAsync()
    {
        var fixture = new Fixture();
        var source = await fixture.SourceService().CreateAsync(new CreateSource(null, "Main forge", "https://forge.example.test", null, "ci", "s3cret-value"), default);
        var project = await fixture.ProjectService().CreateAsync(new CreateProject(source.Id, "acme", "api", "The API", "https://forge.example.test/scm/acme/api.git", null, "main", null), default);
        return (fixture, source, project);
    }

    [Fact]
    [Trait("requirement", "K6")]
    public async Task An_active_project_answers_its_clone_address_and_credential_and_the_answer_is_audited_without_the_value()
    {
        var (fixture, _, project) = await StartAsync();
        var commits = fixture.Unit.Commits;
        fixture.Outbox.Clear();

        var result = await fixture.CloneCredentialService().GetAsync(project.Id, "review", default);

        Assert.Equal(CloneCredentialOutcome.Found, result.Outcome);
        Assert.Equal(new CloneCredential("https://forge.example.test/scm/acme/api.git", "ci", "s3cret-value"), result.Credential);
        var entry = Assert.Single(fixture.Audit.Actions);
        Assert.Equal(("sources", "Project", project.Id.ToString(), "clone-for-review"), entry);
        Assert.DoesNotContain("s3cret-value", entry.ToString(), StringComparison.Ordinal);
        Assert.Equal(commits + 1, fixture.Unit.Commits); // the entry is committed before the credential is handed out
        Assert.Empty(fixture.Outbox.Pending); // no event carries it
    }

    [Fact]
    [Trait("requirement", "K6")]
    public async Task An_unknown_or_deactivated_project_or_source_gets_no_credential_and_no_audit_entry()
    {
        var (fixture, source, project) = await StartAsync();
        var lookup = fixture.CloneCredentialService();
        Assert.Equal(CloneCredentialOutcome.NotFound, (await lookup.GetAsync(Guid.NewGuid(), "review", default)).Outcome);

        project.Deactivate();
        Assert.Equal(CloneCredentialOutcome.Inactive, (await lookup.GetAsync(project.Id, "review", default)).Outcome);
        project.Reactivate();
        source.Deactivate();
        Assert.Equal(CloneCredentialOutcome.Inactive, (await lookup.GetAsync(project.Id, "review", default)).Outcome);
        Assert.Empty(fixture.Audit.Actions);
    }

    [Fact]
    [Trait("requirement", "K6")]
    [Trait("requirement", "S6")]
    public async Task A_source_whose_credential_was_cleared_answers_needs_credential()
    {
        var (fixture, source, project) = await StartAsync();
        source.ClearCredential();
        var result = await fixture.CloneCredentialService().GetAsync(project.Id, "review", default);
        Assert.Equal(CloneCredentialOutcome.NeedsCredential, result.Outcome);
        Assert.Null(result.Credential);
    }

    [Fact]
    [Trait("requirement", "K6")]
    public async Task A_clone_address_on_another_host_gets_no_credential()
    {
        var (fixture, _, project) = await StartAsync();
        project.CloneUrl = "https://elsewhere.example.test/scm/acme/api.git";
        var result = await fixture.CloneCredentialService().GetAsync(project.Id, "review", default);
        Assert.Equal(CloneCredentialOutcome.HostMismatch, result.Outcome);
        Assert.Empty(fixture.Audit.Actions);
    }

    [Theory]
    [Trait("requirement", "K6")]
    [InlineData("https://forge.example.test", "https://forge.example.test/scm/acme/api.git", true)]
    [InlineData("https://FORGE.example.test/", "https://forge.example.test/scm/acme/api.git", true)]
    [InlineData("https://forge.example.test", "https://forge.example.test:7990/scm/acme/api.git", false)]
    [InlineData("https://forge.example.test", "http://forge.example.test/scm/acme/api.git", false)]
    [InlineData("http://forge.example.test", "http://forge.example.test/scm/acme/api.git", true)]
    [InlineData("https://forge.example.test", "https://forge.example.test.evil.test/scm/acme/api.git", false)]
    [InlineData("https://forge.example.test", "https://ci@forge.example.test/scm/acme/api.git", false)]
    [InlineData("https://forge.example.test", "ssh://git@forge.example.test/acme/api.git", false)]
    [InlineData("https://forge.example.test", "not an address", false)]
    public void The_credential_goes_only_to_the_sources_own_host(string baseUrl, string cloneUrl, bool allowed)
        => Assert.Equal(allowed, CloneCredentialService.IsOnSourceHost(baseUrl, cloneUrl));

    [Theory]
    [Trait("requirement", "K6")]
    [InlineData("")]
    [InlineData("review it")]
    [InlineData("review/now")]
    [InlineData("a-purpose-that-is-far-too-long-to-be-a-name-x")]
    public async Task A_purpose_that_is_not_a_short_name_is_refused(string purpose)
    {
        var (fixture, _, project) = await StartAsync();
        await Assert.ThrowsAsync<ArgumentException>(() => fixture.CloneCredentialService().GetAsync(project.Id, purpose, default));
        Assert.Empty(fixture.Audit.Actions);
    }
}
