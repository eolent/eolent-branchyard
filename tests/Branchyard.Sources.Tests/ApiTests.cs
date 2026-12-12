using System;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Text.Json;
using System.Threading.Tasks;
using Branchyard.Sources.Domain;
using Microsoft.EntityFrameworkCore;

namespace Branchyard.Sources.Tests;

/// <summary>The module in a real pipeline: permissions, tenants, versions, idempotency and what a response may show.</summary>
public sealed class ApiTests : IAsyncDisposable
{
    private const string Password = "s3cret-value-9141";
    private readonly SourcesApiHost _host = new();

    public ValueTask DisposeAsync() => _host.DisposeAsync();

    private HttpClient Admin() => _host.Client(SourcesApiHost.AdminA, SourcesApiHost.TenantA);

    private static object NewSource(string name = "Main forge", string url = "https://forge.example.test") => new { name, baseUrl = url, username = "ci", password = Password };

    private static async Task<(JsonElement Body, string Raw, HttpResponseMessage Response)> SendAsync(HttpClient client, HttpMethod method, string url, object? body = null, string? ifMatch = null, string? contentType = null)
    {
        using var request = new HttpRequestMessage(method, url);
        if (body is not null)
        {
            request.Content = SourcesApiHost.Json(body, contentType ?? "application/json");
        }

        if (ifMatch is not null)
        {
            request.Headers.TryAddWithoutValidation("If-Match", ifMatch);
        }

        var response = await client.SendAsync(request);
        var raw = await response.Content.ReadAsStringAsync();
        return (raw.Length > 0 && raw[0] == '{' ? JsonDocument.Parse(raw).RootElement.Clone() : default, raw, response);
    }

    private static async Task<(JsonElement Body, string Etag)> CreateSourceAsync(HttpClient client, object? body = null)
    {
        var (json, raw, response) = await SendAsync(client, HttpMethod.Post, "/api/v1/sources", body ?? NewSource());
        Assert.True(response.StatusCode == HttpStatusCode.Created, raw);
        return (json, response.Headers.ETag!.ToString());
    }

    [Fact]
    [Trait("requirement", "S1")]
    public async Task A_created_source_is_active_and_no_response_ever_shows_the_password()
    {
        var client = Admin();
        var (created, etag) = await CreateSourceAsync(client);
        Assert.Equal("active", created.GetProperty("status").GetString());
        Assert.True(created.GetProperty("hasCredential").GetBoolean());
        var id = created.GetProperty("id").GetString();

        foreach (var url in new[] { "/api/v1/sources", "/api/v1/sources/" + id })
        {
            var (_, raw, _) = await SendAsync(client, HttpMethod.Get, url);
            Assert.DoesNotContain(Password, raw, StringComparison.Ordinal);
            Assert.DoesNotContain("password", raw, StringComparison.OrdinalIgnoreCase);
        }

        var (_, patchRaw, _) = await SendAsync(client, HttpMethod.Patch, "/api/v1/sources/" + id, new { password = Password + "2" }, etag, "application/merge-patch+json");
        Assert.DoesNotContain(Password, patchRaw, StringComparison.Ordinal);
    }

    [Fact]
    [Trait("requirement", "S1")]
    public async Task The_stored_text_is_not_the_password()
    {
        await CreateSourceAsync(Admin());
        await _host.InTenantAsync(SourcesApiHost.TenantA, context =>
        {
            var stored = context.Set<Source>().AsNoTracking().Single().Password;
            Assert.NotNull(stored);
            Assert.DoesNotContain(Password, stored, StringComparison.Ordinal);
        });
    }

    [Fact]
    [Trait("requirement", "S6")]
    public async Task An_address_outside_the_allowed_host_names_is_refused_with_a_reason()
    {
        var (_, raw, response) = await SendAsync(Admin(), HttpMethod.Post, "/api/v1/sources", NewSource(url: "https://elsewhere.example.test"));
        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        Assert.Contains("Sources.Source.HostNotAllowed", raw, StringComparison.Ordinal);
    }

    [Fact]
    [Trait("requirement", "S2")]
    public async Task A_second_source_with_the_same_name_in_another_case_is_refused()
    {
        var client = Admin();
        await CreateSourceAsync(client);
        var (_, raw, response) = await SendAsync(client, HttpMethod.Post, "/api/v1/sources", NewSource(name: "MAIN FORGE", url: "https://other.example.test"));
        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        Assert.Contains("Sources.Source.NameExists", raw, StringComparison.Ordinal);
    }

    [Fact]
    [Trait("requirement", "S6")]
    public async Task Changing_the_address_over_the_api_clears_the_credential()
    {
        var client = Admin();
        var (created, etag) = await CreateSourceAsync(client);
        var id = created.GetProperty("id").GetString();
        var (changed, raw, response) = await SendAsync(client, HttpMethod.Patch, "/api/v1/sources/" + id, new { baseUrl = "https://other.example.test" }, etag, "application/merge-patch+json");
        Assert.True(response.StatusCode == HttpStatusCode.OK, raw);
        Assert.Equal("needsCredential", changed.GetProperty("status").GetString());
        Assert.False(changed.GetProperty("hasCredential").GetBoolean());
    }

    [Fact]
    [Trait("requirement", "X1")]
    public async Task A_change_needs_the_version_and_a_stale_version_is_refused()
    {
        var client = Admin();
        var (created, etag) = await CreateSourceAsync(client);
        var url = "/api/v1/sources/" + created.GetProperty("id").GetString();
        Assert.Equal(HttpStatusCode.PreconditionRequired, (await SendAsync(client, HttpMethod.Patch, url, new { name = "New" }, null, "application/merge-patch+json")).Response.StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await SendAsync(client, HttpMethod.Patch, url, new { name = "New" }, etag, "application/merge-patch+json")).Response.StatusCode);
        Assert.Equal(HttpStatusCode.PreconditionFailed, (await SendAsync(client, HttpMethod.Patch, url, new { name = "Newer" }, etag, "application/merge-patch+json")).Response.StatusCode);
        Assert.Equal(HttpStatusCode.PreconditionRequired, (await SendAsync(client, HttpMethod.Post, url + "/deactivate")).Response.StatusCode);
    }

    [Fact]
    [Trait("requirement", "X1")]
    public async Task Creating_a_source_twice_with_the_same_idempotency_key_returns_the_first_result()
    {
        var client = Admin();
        using var first = new HttpRequestMessage(HttpMethod.Post, "/api/v1/sources") { Content = SourcesApiHost.Json(NewSource()) };
        first.Headers.Add("Idempotency-Key", "key-1");
        using var second = new HttpRequestMessage(HttpMethod.Post, "/api/v1/sources") { Content = SourcesApiHost.Json(NewSource()) };
        second.Headers.Add("Idempotency-Key", "key-1");
        var one = await client.SendAsync(first);
        var two = await client.SendAsync(second);
        Assert.Equal(HttpStatusCode.Created, one.StatusCode);
        Assert.Equal(await one.Content.ReadAsStringAsync(), await two.Content.ReadAsStringAsync());
        var list = await SourcesApiHost.ReadAsync(await client.GetAsync("/api/v1/sources"));
        Assert.Single(list.GetProperty("items").EnumerateArray());
    }

    [Fact]
    [Trait("requirement", "S1")]
    public async Task Without_the_permission_nothing_is_allowed_and_another_tenant_sees_nothing()
    {
        var (created, _) = await CreateSourceAsync(Admin());
        var url = "/api/v1/sources/" + created.GetProperty("id").GetString();
        var nobody = _host.Client(SourcesApiHost.NoRoleA, SourcesApiHost.TenantA);
        Assert.Equal(HttpStatusCode.Forbidden, (await nobody.GetAsync("/api/v1/sources")).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await nobody.GetAsync("/api/v1/pull-requests")).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await SendAsync(nobody, HttpMethod.Post, "/api/v1/sources", NewSource(name: "x"))).Response.StatusCode);

        var other = _host.Client(SourcesApiHost.AdminB, SourcesApiHost.TenantB);
        Assert.Equal(HttpStatusCode.NotFound, (await other.GetAsync(url)).StatusCode);
        var list = await SourcesApiHost.ReadAsync(await other.GetAsync("/api/v1/sources"));
        Assert.Empty(list.GetProperty("items").EnumerateArray());
    }

    [Fact]
    [Trait("requirement", "P1")]
    [Trait("requirement", "P3")]
    public async Task A_project_is_added_followed_and_deactivated_over_the_api()
    {
        var client = Admin();
        var (source, _) = await CreateSourceAsync(client);
        var project = new { sourceId = source.GetProperty("id").GetString(), hostKey = "ACME", repoKey = "api", name = "API", cloneUrl = "https://forge.example.test/scm/acme/api.git" };
        var (created, raw, response) = await SendAsync(client, HttpMethod.Post, "/api/v1/projects", project);
        Assert.True(response.StatusCode == HttpStatusCode.Created, raw);
        Assert.Equal("acme", created.GetProperty("hostKey").GetString());
        Assert.True(created.GetProperty("isFollowed").GetBoolean());
        Assert.Equal(HttpStatusCode.BadRequest, (await SendAsync(client, HttpMethod.Post, "/api/v1/projects", project)).Response.StatusCode);

        var url = "/api/v1/projects/" + created.GetProperty("id").GetString();
        var (followed, _, followResponse) = await SendAsync(client, HttpMethod.Patch, url, new { isFollowed = false }, response.Headers.ETag!.ToString(), "application/merge-patch+json");
        Assert.Equal(HttpStatusCode.OK, followResponse.StatusCode);
        Assert.False(followed.GetProperty("isFollowed").GetBoolean());
        var (off, _, _) = await SendAsync(client, HttpMethod.Post, url + "/deactivate", null, followResponse.Headers.ETag!.ToString());
        Assert.Equal("deactivated", off.GetProperty("status").GetString());
        Assert.False(off.GetProperty("isFollowed").GetBoolean());
    }

    private async Task<Guid> SeedPullRequestsAsync()
    {
        var projectId = Guid.CreateVersion7();
        var now = new DateTimeOffset(2026, 12, 11, 10, 0, 0, TimeSpan.Zero);
        await _host.InTenantAsync(SourcesApiHost.TenantA, context =>
        {
            var sourceId = Guid.CreateVersion7();
            context.Set<Source>().Add(new Source { Id = sourceId, Name = "S", NameKey = "s", BaseUrl = "https://forge.example.test", BaseUrlKey = "https://forge.example.test", Username = "ci", Status = SourceStatus.NeedsCredential, CreatedAt = now, UpdatedAt = now });
            context.Set<Project>().Add(new Project { Id = projectId, SourceId = sourceId, HostKey = "acme", RepoKey = "api", Name = "API", CloneUrl = "https://x.test/a.git", CreatedAt = now, UpdatedAt = now });
            PullRequest Make(int number, string title, string state, int minutes, string? author = "Dana")
            {
                var seen = new ObservedPullRequest(number, title, author, "feature/" + number, "main", "c" + number, "acme/api", null, now, now.AddMinutes(minutes));
                var pr = PullRequest.FirstSeen(Guid.CreateVersion7(), projectId, "acme/api", seen, now);
                if (state != PullRequestState.Open)
                {
                    pr.Close(state, now.AddHours(1));
                }

                return pr;
            }

            context.Set<PullRequest>().AddRange(Make(1, "Oldest open", "open", 1), Make(2, "Newest open", "open", 30), Make(3, "A merged one", "merged", 10), Make(4, "Needs Review", "open", 20, "Rita"));
        });
        return projectId;
    }

    private async Task<string[]> TitlesAsync(string query)
    {
        var list = await SourcesApiHost.ReadAsync(await Admin().GetAsync("/api/v1/pull-requests" + query));
        return [.. list.GetProperty("items").EnumerateArray().Select(static i => i.GetProperty("title").GetString()!)];
    }

    [Fact]
    [Trait("requirement", "R6")]
    public async Task The_list_is_open_by_default_newest_host_update_first()
    {
        await SeedPullRequestsAsync();
        Assert.Equal(["Newest open", "Needs Review", "Oldest open"], await TitlesAsync(string.Empty));
    }

    [Fact]
    [Trait("requirement", "R6")]
    public async Task The_list_filters_by_states_project_and_text()
    {
        var projectId = await SeedPullRequestsAsync();
        Assert.Equal(["A merged one"], await TitlesAsync("?filter[state]=merged"));
        Assert.Equal(4, (await TitlesAsync("?filter[state]=open,merged,declined,gone")).Length);
        Assert.Equal(["Newest open", "Needs Review", "A merged one"], await TitlesAsync("?filter[state]=merged,open&filter[projectId]=" + projectId + "&q=ne"));
        Assert.Equal(3, (await TitlesAsync("?filter[projectId]=" + projectId)).Length);
        Assert.Empty(await TitlesAsync("?filter[projectId]=" + Guid.NewGuid()));
        Assert.Equal(["Needs Review"], await TitlesAsync("?q=RITA"));
        Assert.Equal(["Needs Review"], await TitlesAsync("?q=needs%20review"));
        Assert.Equal(["Oldest open"], await TitlesAsync("?q=feature/1"));
        Assert.Equal(HttpStatusCode.BadRequest, (await Admin().GetAsync("/api/v1/pull-requests?filter[state]=")).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await Admin().GetAsync("/api/v1/pull-requests?filter[state]=nonsense")).StatusCode);
    }

    [Fact]
    [Trait("requirement", "R6")]
    public async Task A_cursor_continues_the_list_after_the_last_item()
    {
        await SeedPullRequestsAsync();
        var client = Admin();
        var page = await SourcesApiHost.ReadAsync(await client.GetAsync("/api/v1/pull-requests?limit=2"));
        Assert.Equal(["Newest open", "Needs Review"], page.GetProperty("items").EnumerateArray().Select(static i => i.GetProperty("title").GetString()));
        var cursor = page.GetProperty("nextCursor").GetString();
        var next = await SourcesApiHost.ReadAsync(await client.GetAsync("/api/v1/pull-requests?limit=2&cursor=" + Uri.EscapeDataString(cursor!)));
        Assert.Equal(["Oldest open"], next.GetProperty("items").EnumerateArray().Select(static i => i.GetProperty("title").GetString()));
    }

    [Fact]
    [Trait("requirement", "R8")]
    public async Task A_pull_request_has_no_operation_that_changes_it()
    {
        var projectId = await SeedPullRequestsAsync();
        Assert.NotEqual(Guid.Empty, projectId);
        var client = Admin();
        var list = await SourcesApiHost.ReadAsync(await client.GetAsync("/api/v1/pull-requests"));
        var url = "/api/v1/pull-requests/" + list.GetProperty("items")[0].GetProperty("id").GetString();
        Assert.Equal(HttpStatusCode.MethodNotAllowed, (await SendAsync(client, HttpMethod.Patch, url, new { title = "x" })).Response.StatusCode);
        Assert.Equal(HttpStatusCode.MethodNotAllowed, (await client.DeleteAsync(url)).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await client.GetAsync("/api/v1/pull-requests/not-a-guid")).StatusCode);
    }

    [Fact]
    [Trait("requirement", "S3")]
    public async Task A_connection_test_answers_the_version_or_a_stable_code_and_never_the_credential()
    {
        var client = Admin();
        var (created, _) = await CreateSourceAsync(client);
        var url = "/api/v1/sources/" + created.GetProperty("id").GetString() + "/test-connection";

        var (ok, raw, response) = await SendAsync(client, HttpMethod.Post, url);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.True(ok.GetProperty("success").GetBoolean());
        Assert.Equal("4.4.1", ok.GetProperty("serverVersion").GetString());
        Assert.DoesNotContain(Password, raw, StringComparison.Ordinal);
        Assert.Equal(Password, _host.CodeHost.Connections.Single().Password); // the client got it for the call, nobody else

        _host.CodeHost.Failure = new Branchyard.Sources.Application.CodeHostException("unreachable");
        var (failed, failedRaw, failedResponse) = await SendAsync(client, HttpMethod.Post, url);
        Assert.Equal(HttpStatusCode.OK, failedResponse.StatusCode);
        Assert.False(failed.GetProperty("success").GetBoolean());
        Assert.Equal("unreachable", failed.GetProperty("errorCode").GetString());
        Assert.DoesNotContain(Password, failedRaw, StringComparison.Ordinal);
    }

    [Fact]
    [Trait("requirement", "S3")]
    public async Task Testing_and_discovering_need_their_own_permissions_and_stay_in_the_tenant()
    {
        var (created, _) = await CreateSourceAsync(Admin());
        var id = created.GetProperty("id").GetString();
        var nobody = _host.Client(SourcesApiHost.NoRoleA, SourcesApiHost.TenantA);
        Assert.Equal(HttpStatusCode.Forbidden, (await SendAsync(nobody, HttpMethod.Post, $"/api/v1/sources/{id}/test-connection")).Response.StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await SendAsync(nobody, HttpMethod.Get, $"/api/v1/sources/{id}/repositories")).Response.StatusCode);

        var other = _host.Client(SourcesApiHost.AdminB, SourcesApiHost.TenantB);
        Assert.Equal(HttpStatusCode.NotFound, (await SendAsync(other, HttpMethod.Post, $"/api/v1/sources/{id}/test-connection")).Response.StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await SendAsync(other, HttpMethod.Get, $"/api/v1/sources/{id}/repositories")).Response.StatusCode);
        Assert.Empty(_host.CodeHost.Connections);
    }

    [Fact]
    [Trait("requirement", "P1")]
    public async Task Discovery_lists_what_the_host_offers_and_names_a_failure_without_the_hosts_text()
    {
        var client = Admin();
        var (created, _) = await CreateSourceAsync(client);
        var url = "/api/v1/sources/" + created.GetProperty("id").GetString() + "/repositories";

        var (page, _, response) = await SendAsync(client, HttpMethod.Get, url + "?hostKey=OPS&start=3");
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal("OPS", page.GetProperty("items")[0].GetProperty("hostKey").GetString());
        Assert.Equal(JsonValueKind.Null, page.GetProperty("nextStart").ValueKind);
        await _host.InTenantAsync(SourcesApiHost.TenantA, context => Assert.Empty(context.Set<Project>())); // nothing is stored

        Assert.Equal(HttpStatusCode.BadRequest, (await SendAsync(client, HttpMethod.Get, url + "?start=-1")).Response.StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await SendAsync(client, HttpMethod.Get, url + "?start=abc")).Response.StatusCode);

        _host.CodeHost.Failure = new Branchyard.Sources.Application.CodeHostException("unreachable");
        var (_, raw, failed) = await SendAsync(client, HttpMethod.Get, url);
        Assert.Equal(HttpStatusCode.BadGateway, failed.StatusCode);
        Assert.Contains("Sources.CodeHost.Unreachable", raw, StringComparison.Ordinal);
        Assert.DoesNotContain(Password, raw, StringComparison.Ordinal);
    }

    [Fact]
    [Trait("requirement", "R7")]
    public async Task A_refresh_polls_now_and_a_second_one_within_ten_seconds_is_refused_with_429_for_the_project_and_the_source()
    {
        var client = Admin();
        var (source, _) = await CreateSourceAsync(client);
        var sourceId = source.GetProperty("id").GetString();
        var (project, _, created) = await SendAsync(client, HttpMethod.Post, "/api/v1/projects", new { sourceId, hostKey = "ACME", repoKey = "api", name = "API", cloneUrl = "https://forge.example.test/scm/acme/api.git" });
        Assert.Equal(HttpStatusCode.Created, created.StatusCode);
        var projectId = project.GetProperty("id").GetString();

        var (first, raw, response) = await SendAsync(client, HttpMethod.Post, $"/api/v1/projects/{projectId}/refresh");
        Assert.True(response.StatusCode == HttpStatusCode.OK, raw);
        Assert.Equal(1, first.GetProperty("projectsPolled").GetInt32());
        Assert.DoesNotContain(Password, raw, StringComparison.Ordinal);

        foreach (var url in new[] { $"/api/v1/projects/{projectId}/refresh", $"/api/v1/sources/{sourceId}/refresh" })
        {
            var (_, tooSoon, refused) = await SendAsync(client, HttpMethod.Post, url);
            Assert.Equal(HttpStatusCode.TooManyRequests, refused.StatusCode);
            Assert.Contains("Sources.Refresh.TooSoon", tooSoon, StringComparison.Ordinal);
        }

        var (shown, _, _) = await SendAsync(client, HttpMethod.Get, $"/api/v1/projects/{projectId}");
        Assert.Equal("ok", shown.GetProperty("lastPollStatus").GetString());
        var (sourceShown, _, _) = await SendAsync(client, HttpMethod.Get, $"/api/v1/sources/{sourceId}");
        Assert.Equal("never", sourceShown.GetProperty("lastPollStatus").GetString()); // one project was checked, not the source
        Assert.NotEqual(JsonValueKind.Null, sourceShown.GetProperty("lastPolledAt").ValueKind); // but it counts as a poll for the ten seconds
    }

    [Fact]
    [Trait("requirement", "R7")]
    public async Task A_refresh_needs_its_permission_stays_in_the_tenant_and_refuses_a_project_that_is_not_followed()
    {
        var client = Admin();
        var (source, _) = await CreateSourceAsync(client);
        var sourceId = source.GetProperty("id").GetString();
        var (project, _, _) = await SendAsync(client, HttpMethod.Post, "/api/v1/projects", new { sourceId, hostKey = "ACME", repoKey = "api", name = "API", cloneUrl = "https://forge.example.test/scm/acme/api.git", isFollowed = false });
        var projectId = project.GetProperty("id").GetString();

        var nobody = _host.Client(SourcesApiHost.NoRoleA, SourcesApiHost.TenantA);
        Assert.Equal(HttpStatusCode.Forbidden, (await SendAsync(nobody, HttpMethod.Post, $"/api/v1/projects/{projectId}/refresh")).Response.StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await SendAsync(nobody, HttpMethod.Post, $"/api/v1/sources/{sourceId}/refresh")).Response.StatusCode);

        var other = _host.Client(SourcesApiHost.AdminB, SourcesApiHost.TenantB);
        Assert.Equal(HttpStatusCode.NotFound, (await SendAsync(other, HttpMethod.Post, $"/api/v1/projects/{projectId}/refresh")).Response.StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await SendAsync(other, HttpMethod.Post, $"/api/v1/sources/{sourceId}/refresh")).Response.StatusCode);

        var (_, raw, notFollowed) = await SendAsync(client, HttpMethod.Post, $"/api/v1/projects/{projectId}/refresh");
        Assert.Equal(HttpStatusCode.Conflict, notFollowed.StatusCode);
        Assert.Contains("Sources.Project.NotFollowed", raw, StringComparison.Ordinal);
        Assert.Empty(_host.CodeHost.Connections);
    }
}
