using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using Branchyard.Sources.Application;
using Branchyard.Sources.Domain;
using Branchyard.Sources.Infrastructure;
using Eolent.Kernel.Data;
using Eolent.Kernel.Data.PostgreSql;
using Eolent.Kernel.Persistence;
using Eolent.Kernel.Tenants;
using Eolent.Kernel.Testing.Data.PostgreSql;
using Microsoft.EntityFrameworkCore;

namespace Branchyard.Sources.Tests;

/// <summary>The context of the module's model on its own: the application owns the migrations, the tests build the schema from the model.</summary>
public sealed class DataContext(DbContextOptions<DataContext> options, IEnumerable<IModuleModel> models)
    : EolentDbContext(options, new AmbientTenantContext(), null, models);

/// <summary>One PostgreSQL server in Docker for all tests of the collection and a database of its own per test.</summary>
public sealed class PostgreSqlFixture : IAsyncLifetime, IAsyncDisposable
{
    private readonly PostgreSqlTestServer _server = new();

    public Task InitializeAsync() => _server.StartAsync();

    public async Task DisposeAsync() => await _server.DisposeAsync();

    ValueTask IAsyncDisposable.DisposeAsync() => _server.DisposeAsync();

    public string ConnectionString(string name) => _server.Database(name, static connectionString =>
    {
        var builder = new DbContextOptionsBuilder<DataContext>();
        builder.UseEolentPostgreSql(connectionString);
        using var context = new DataContext(builder.Options, [new SourcesModel()]);
        context.Database.EnsureCreated();
    });
}

[CollectionDefinition("postgresql")]
public sealed class PostgreSqlGroup : ICollectionFixture<PostgreSqlFixture>
{
}

/// <summary>What the database itself enforces for the module (ERD sections 2 to 4), on a real PostgreSQL: unique keys, check constraints, composite foreign keys, and queries that must translate.</summary>
[Collection("postgresql")]
[Trait("Category", "Database")]
public sealed class PostgreSqlTests(PostgreSqlFixture fixture)
{
    private static readonly Guid TenantA = Guid.Parse("aaaaaaaa-0000-4000-8000-000000000001");
    private static readonly Guid TenantB = Guid.Parse("bbbbbbbb-0000-4000-8000-000000000002");
    private static readonly DateTimeOffset Now = new(2026, 12, 11, 10, 0, 0, TimeSpan.Zero);

    private DataContext Open(string database)
    {
        var builder = new DbContextOptionsBuilder<DataContext>();
        builder.UseEolentPostgreSql(fixture.ConnectionString(database));
        return new DataContext(builder.Options, [new SourcesModel()]);
    }

    private static Source NewSource(string name = "Main forge", string url = "https://forge.example.test", string status = SourceStatus.Active, string? password = "protected")
        => new()
        {
            Id = Guid.CreateVersion7(),
            Kind = SourceKinds.BitbucketServer,
            Name = name,
            NameKey = ComparisonKey.Of(name),
            BaseUrl = url,
            BaseUrlKey = ComparisonKey.Of(url),
            AuthScheme = AuthSchemes.Basic,
            Username = "ci",
            Password = password,
            Status = status,
            LastPollStatus = PollStatus.Never,
            CreatedAt = Now,
            UpdatedAt = Now,
        };

    private static Project NewProject(Guid sourceId, string repo = "api")
        => new() { Id = Guid.CreateVersion7(), SourceId = sourceId, HostKey = "acme", RepoKey = repo, Name = repo, CloneUrl = "https://forge.example.test/scm/acme/" + repo + ".git", Status = ProjectStatus.Active, LastPollStatus = PollStatus.Never, CreatedAt = Now, UpdatedAt = Now };

    private static PullRequest NewPullRequest(Guid projectId, int number, string title = "A change", int minutes = 0, string? author = "Dana")
        => PullRequest.FirstSeen(Guid.CreateVersion7(), projectId, "acme/api", new ObservedPullRequest(number, title, author, "feature/" + number, "main", "c" + number, "acme/api", null, Now, Now.AddMinutes(minutes)), Now);

    private static async Task SaveAsync(DataContext context, params object[] entities)
    {
        context.AddRange(entities);
        await context.SaveChangesAsync();
    }

    // The data layer turns a unique violation into UniqueViolationException and leaves other refusals (a check, a foreign key) as DbUpdateException; either way the chain names the constraint.
    private static async Task<string> ConstraintAsync(Func<Task> action)
    {
        var failure = await Assert.ThrowsAnyAsync<Exception>(action);
        Assert.True(failure is DbUpdateException or UniqueViolationException, failure.ToString());
        return failure.ToString();
    }

    [Fact]
    [Trait("requirement", "S2")]
    public async Task The_name_and_the_kind_with_the_address_are_unique_per_tenant()
    {
        using (AmbientTenantContext.Use(TenantA))
        {
            await using var context = Open(nameof(The_name_and_the_kind_with_the_address_are_unique_per_tenant));
            await SaveAsync(context, NewSource());
            await using var second = Open(nameof(The_name_and_the_kind_with_the_address_are_unique_per_tenant));
            Assert.Contains("IX_sources_sources_TenantId_NameKey", await ConstraintAsync(() => SaveAsync(second, NewSource(url: "https://other.example.test"))), StringComparison.Ordinal);
            await using var third = Open(nameof(The_name_and_the_kind_with_the_address_are_unique_per_tenant));
            Assert.Contains("IX_sources_sources_TenantId_Kind_BaseUrlKey", await ConstraintAsync(() => SaveAsync(third, NewSource(name: "Another"))), StringComparison.Ordinal);
        }

        using (AmbientTenantContext.Use(TenantB))
        {
            await using var context = Open(nameof(The_name_and_the_kind_with_the_address_are_unique_per_tenant));
            await SaveAsync(context, NewSource());
        }
    }

    [Fact]
    [Trait("requirement", "P1")]
    public async Task A_repository_is_added_once_per_source()
    {
        using var scope = AmbientTenantContext.Use(TenantA);
        var database = nameof(A_repository_is_added_once_per_source);
        await using var context = Open(database);
        var source = NewSource();
        var other = NewSource(name: "Other", url: "https://other.example.test");
        await SaveAsync(context, source, other);
        await SaveAsync(context, NewProject(source.Id), NewProject(other.Id));
        await using var again = Open(database);
        Assert.Contains("IX_sources_projects_TenantId_SourceId_HostKey_RepoKey", await ConstraintAsync(() => SaveAsync(again, NewProject(source.Id))), StringComparison.Ordinal);
    }

    [Fact]
    [Trait("requirement", "R3")]
    public async Task Two_writers_that_save_the_same_pull_request_at_once_leave_exactly_one_row()
    {
        using var scope = AmbientTenantContext.Use(TenantA);
        var database = nameof(Two_writers_that_save_the_same_pull_request_at_once_leave_exactly_one_row);
        Guid projectId;
        await using (var setup = Open(database))
        {
            var source = NewSource();
            var project = NewProject(source.Id);
            projectId = project.Id;
            await SaveAsync(setup, source, project);
        }

        async Task<bool> TryInsertAsync()
        {
            await using var context = Open(database);
            context.Add(NewPullRequest(projectId, 7));
            try
            {
                await context.SaveChangesAsync();
                return true;
            }
            catch (Exception failure) when (failure is DbUpdateException or UniqueViolationException)
            {
                return false;
            }
        }

        var results = await Task.WhenAll(Enumerable.Range(0, 8).Select(_ => Task.Run(TryInsertAsync)));
        Assert.Single(results, static r => r);
        await using var check = Open(database);
        Assert.Equal(1, await check.Set<PullRequest>().CountAsync());
    }

    [Fact]
    [Trait("requirement", "S1")]
    public async Task An_active_source_without_a_credential_is_refused_by_the_database()
    {
        using var scope = AmbientTenantContext.Use(TenantA);
        await using var context = Open(nameof(An_active_source_without_a_credential_is_refused_by_the_database));
        Assert.Contains("ck_sources_sources_credential", await ConstraintAsync(() => SaveAsync(context, NewSource(password: null))), StringComparison.Ordinal);
        await using var waiting = Open(nameof(An_active_source_without_a_credential_is_refused_by_the_database));
        await SaveAsync(waiting, NewSource(password: null, status: SourceStatus.NeedsCredential));
    }

    [Fact]
    [Trait("requirement", "P4")]
    public async Task A_deactivated_project_cannot_be_followed()
    {
        using var scope = AmbientTenantContext.Use(TenantA);
        var database = nameof(A_deactivated_project_cannot_be_followed);
        await using var context = Open(database);
        var source = NewSource();
        await SaveAsync(context, source);
        var project = NewProject(source.Id);
        project.Status = ProjectStatus.Deactivated;
        project.IsFollowed = true;
        await using var other = Open(database);
        Assert.Contains("ck_sources_projects_followed", await ConstraintAsync(() => SaveAsync(other, project)), StringComparison.Ordinal);
    }

    [Fact]
    [Trait("requirement", "R5")]
    [Trait("requirement", "R2")]
    public async Task A_pull_request_with_an_unknown_origin_must_be_marked_as_from_a_fork_and_a_closed_one_must_have_a_closing_time()
    {
        using var scope = AmbientTenantContext.Use(TenantA);
        var database = nameof(A_pull_request_with_an_unknown_origin_must_be_marked_as_from_a_fork_and_a_closed_one_must_have_a_closing_time);
        await using var context = Open(database);
        var source = NewSource();
        var project = NewProject(source.Id);
        await SaveAsync(context, source, project);

        var unmarked = NewPullRequest(project.Id, 1);
        unmarked.FromRepoKey = null;
        unmarked.IsFromFork = false;
        await using var a = Open(database);
        Assert.Contains("ck_sources_pull_requests_fork", await ConstraintAsync(() => SaveAsync(a, unmarked)), StringComparison.Ordinal);

        var inconsistent = NewPullRequest(project.Id, 2);
        inconsistent.State = PullRequestState.Merged;
        await using var b = Open(database);
        Assert.Contains("ck_sources_pull_requests_closed", await ConstraintAsync(() => SaveAsync(b, inconsistent)), StringComparison.Ordinal);

        var wrongNumber = NewPullRequest(project.Id, 0);
        await using var c = Open(database);
        Assert.Contains("ck_sources_pull_requests_number", await ConstraintAsync(() => SaveAsync(c, wrongNumber)), StringComparison.Ordinal);
    }

    [Fact]
    [Trait("requirement", "S2")]
    public async Task A_project_cannot_point_at_a_source_of_another_tenant()
    {
        var database = nameof(A_project_cannot_point_at_a_source_of_another_tenant);
        Source foreign;
        using (AmbientTenantContext.Use(TenantB))
        {
            await using var context = Open(database);
            foreign = NewSource();
            await SaveAsync(context, foreign);
        }

        using var scope = AmbientTenantContext.Use(TenantA);
        await using var mine = Open(database);
        Assert.Contains("FK_sources_projects", await ConstraintAsync(() => SaveAsync(mine, NewProject(foreign.Id))), StringComparison.Ordinal);
    }

    [Fact]
    [Trait("requirement", "R6")]
    public async Task The_list_filters_by_text_state_and_project_and_pages_newest_host_update_first_on_postgresql()
    {
        using var scope = AmbientTenantContext.Use(TenantA);
        var database = nameof(The_list_filters_by_text_state_and_project_and_pages_newest_host_update_first_on_postgresql);
        await using (var setup = Open(database))
        {
            var source = NewSource();
            var project = NewProject(source.Id);
            await SaveAsync(setup, source, project);
            var rows = Enumerable.Range(1, 5).Select(i => NewPullRequest(project.Id, i, i == 3 ? "Needs REVIEW" : "Change " + i, minutes: i * 10, author: i == 4 ? "Rita" : "Dana")).ToList();
            rows[0].UpdatedAtHost = null; // the host gave no update time: it sorts by when it was first seen
            rows[1].Close(PullRequestState.Merged, Now.AddHours(2));
            await SaveAsync(setup, [.. rows]);
        }

        await using var context = Open(database);
        var store = new EfPullRequestStore(context);
        var all = await store.ListAsync(10, null, new PullRequestFilter(States: [PullRequestState.Open, PullRequestState.Merged]), default);
        Assert.Equal([5, 4, 3, 2, 1], all.Items.Select(static p => p.Number));

        var open = await store.ListAsync(10, null, new PullRequestFilter(States: [PullRequestState.Open]), default);
        Assert.Equal([5, 4, 3, 1], open.Items.Select(static p => p.Number));
        Assert.Equal([3], (await store.ListAsync(10, null, new PullRequestFilter(Text: "needs review"), default)).Items.Select(static p => p.Number));
        Assert.Equal([4], (await store.ListAsync(10, null, new PullRequestFilter(Text: "RITA"), default)).Items.Select(static p => p.Number));
        Assert.Equal([3], (await store.ListAsync(10, null, new PullRequestFilter(Text: "feature/3"), default)).Items.Select(static p => p.Number));
        Assert.Equal(4, await store.CountAsync(new PullRequestFilter(States: [PullRequestState.Open]), default));

        var first = await store.ListAsync(2, null, new PullRequestFilter(States: []), default);
        Assert.True(first.HasMore);
        var last = first.Items[^1];
        var second = await store.ListAsync(2, new ListPosition(last.UpdatedAtHost ?? last.FirstSeenAt, last.Id), new PullRequestFilter(States: []), default);
        Assert.Equal([5, 4, 3, 2], first.Items.Concat(second.Items).Select(static p => p.Number));
    }

    [Fact]
    [Trait("requirement", "K5")]
    public async Task Projects_are_found_by_keys_and_by_text_and_sources_by_name_key_on_postgresql()
    {
        using var scope = AmbientTenantContext.Use(TenantA);
        var database = nameof(Projects_are_found_by_keys_and_by_text_and_sources_by_name_key_on_postgresql);
        await using (var setup = Open(database))
        {
            var first = NewSource();
            var second = NewSource(name: "Second", url: "https://other.example.test");
            await SaveAsync(setup, first, second);
            await SaveAsync(setup, NewProject(first.Id), NewProject(second.Id), NewProject(first.Id, "web"));
        }

        await using var context = Open(database);
        var projects = new EfProjectStore(context);
        Assert.Equal(2, (await projects.FindByKeysAsync("acme", "api", 2, default)).Count);
        Assert.Single(await projects.FindByKeysAsync("acme", "web", 2, default));
        Assert.Equal(3, (await projects.SearchAsync("ACME", 10, default)).Count);
        Assert.Single(await projects.SearchAsync("WEB", 10, default));
        var sources = new EfSourceStore(context);
        Assert.NotNull(await sources.FindByNameKeyAsync("second", null, default));
        Assert.Null(await sources.FindByNameKeyAsync("second", (await sources.FindByNameKeyAsync("second", null, default))!.Id, default));
        Assert.Equal(2, (await sources.ListAsync(1, null, default)).Items.Count + (await sources.ListAsync(10, null, default)).Items.Count - 1);
    }

    [Fact]
    public async Task The_poll_queries_translate_and_order_the_least_recently_polled_first_on_postgresql()
    {
        using var scope = AmbientTenantContext.Use(TenantA);
        var database = nameof(The_poll_queries_translate_and_order_the_least_recently_polled_first_on_postgresql);
        Guid sourceId, never, old, recent, notFollowed, deactivated;
        await using (var setup = Open(database))
        {
            var source = NewSource();
            var waiting = NewSource(name: "Waiting", url: "https://other.example.test", status: SourceStatus.NeedsCredential, password: null);
            var off = NewSource(name: "Off", url: "https://off.example.test", status: SourceStatus.Deactivated);
            sourceId = source.Id;
            var a = NewProject(source.Id, "never");
            var b = NewProject(source.Id, "old");
            var c = NewProject(source.Id, "recent");
            var d = NewProject(source.Id, "notfollowed");
            var e = NewProject(source.Id, "deactivated");
            foreach (var project in new[] { a, b, c })
            {
                project.IsFollowed = true;
            }

            b.LastPolledAt = Now.AddHours(-2);
            c.LastPolledAt = Now.AddMinutes(-2);
            e.Status = ProjectStatus.Deactivated;
            (never, old, recent, notFollowed, deactivated) = (a.Id, b.Id, c.Id, d.Id, e.Id);
            await SaveAsync(setup, source, waiting, off);
            await SaveAsync(setup, a, b, c, d, e);
            var open1 = NewPullRequest(a.Id, 1);
            var open2 = NewPullRequest(a.Id, 2);
            var closed = NewPullRequest(a.Id, 3);
            closed.Close(PullRequestState.Merged, Now);
            await SaveAsync(setup, open1, open2, closed);
        }

        await using var context = Open(database);
        Assert.Equal(sourceId, Assert.Single(await new EfSourceStore(context).ListPollableIdsAsync(default))); // active with a credential, nothing else
        var followed = await new EfProjectStore(context).ListFollowedIdsAsync(sourceId, default);
        Assert.Equal([never, old, recent], followed); // never polled first, then the oldest
        Assert.DoesNotContain(notFollowed, followed);
        Assert.DoesNotContain(deactivated, followed);

        var pulls = new EfPullRequestStore(context);
        Assert.Equal(2, (await pulls.ListOpenTrackedAsync(never, default)).Count);
        var found = (await pulls.FindTrackedByNumbersAsync(never, [1, 3, 9], default)).Select(static r => r.Number).Order().ToList();
        Assert.Equal(2, found.Count);
        Assert.Equal((1, 3), (found[0], found[1]));
        Assert.Empty(await pulls.FindTrackedByNumbersAsync(old, [1, 3], default));
    }
}
