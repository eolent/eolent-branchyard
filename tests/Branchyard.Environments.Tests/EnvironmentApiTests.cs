using System;
using System.Collections.Generic;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Threading.Tasks;

namespace Branchyard.Environments.Tests;

/// <summary>The operations of environments over HTTP: a tenant sees and changes only its own, a person without the permission is refused, and Deploy and Destroy work end to end with a recording engine.</summary>
public sealed class EnvironmentApiTests
{
    private static readonly Uri Environments = new("/api/v1/environments", UriKind.Relative);

    private static Dictionary<string, object?> Body(string name = "Cart review") => new()
    {
        ["name"] = name,
        ["templateVersionId"] = Templates.VersionId,
        ["components"] = new[] { new Dictionary<string, object?> { ["component"] = "web", ["pullRequestId"] = Sources.OpenPullRequest } },
    };

    private static async Task<(Guid Id, string ETag)> CreateAsync(EnvironmentsApiHost host, Guid subject, Guid tenant)
    {
        using var client = host.Client(subject, tenant);
        using var request = new HttpRequestMessage(HttpMethod.Post, Environments) { Content = EnvironmentsApiHost.Json(Body()) };
        request.Headers.Add("Idempotency-Key", Guid.NewGuid().ToString());
        using var response = await client.SendAsync(request);
        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        var json = await EnvironmentsApiHost.ReadAsync(response);
        Assert.Equal("shopa", json.GetProperty("hostName").GetString());
        Assert.Equal("queued", json.GetProperty("lastDeployment").GetProperty("state").GetString());
        Assert.False(json.TryGetProperty("protectedSecret", out _));
        return (json.GetProperty("id").GetGuid(), response.Headers.ETag!.Tag);
    }

    [Fact]
    public async Task E1_D1_E6_an_administrator_deploys_and_destroys_an_environment()
    {
        await using var host = new EnvironmentsApiHost();
        using var client = host.Client(EnvironmentsApiHost.AdminA, EnvironmentsApiHost.TenantA);
        using (var options = await client.GetAsync(new Uri("/api/v1/environment-options", UriKind.Relative)))
        {
            Assert.Equal(HttpStatusCode.OK, options.StatusCode);
            var item = (await EnvironmentsApiHost.ReadAsync(options)).GetProperty("items")[0];
            Assert.Equal(Templates.VersionId, item.GetProperty("versionId").GetGuid());
            Assert.Equal(2, item.GetProperty("freeHostNames").GetArrayLength());
        }

        var (id, _) = await CreateAsync(host, EnvironmentsApiHost.AdminA, EnvironmentsApiHost.TenantA);
        Assert.Equal(new Application.WorkResult(0, 1, 0, 1), await host.WorkAsync(EnvironmentsApiHost.TenantA));

        var row = new Uri($"/api/v1/environments/{id}", UriKind.Relative);
        string etag;
        using (var read = await client.GetAsync(row))
        {
            var json = await EnvironmentsApiHost.ReadAsync(read);
            Assert.Equal("running", json.GetProperty("observedState").GetString());
            Assert.Equal("succeeded", json.GetProperty("lastDeployment").GetProperty("state").GetString());
            Assert.Equal("https://web-shopa.preview.example.test", json.GetProperty("links")[1].GetProperty("url").GetString());
            etag = read.Headers.ETag!.Tag;
        }

        using (var deployments = await client.GetAsync(new Uri($"/api/v1/environments/{id}/deployments", UriKind.Relative)))
        {
            var slots = (await EnvironmentsApiHost.ReadAsync(deployments)).GetProperty("items")[0].GetProperty("slots");
            Assert.Equal(42, slots[2].GetProperty("pullRequestNumber").GetInt32());
        }

        using (var destroy = new HttpRequestMessage(HttpMethod.Post, new Uri($"/api/v1/environments/{id}/destroy", UriKind.Relative)))
        {
            destroy.Headers.TryAddWithoutValidation("If-Match", etag);
            using var destroyed = await client.SendAsync(destroy);
            Assert.Equal(HttpStatusCode.OK, destroyed.StatusCode);
            Assert.Equal("destroyed", (await EnvironmentsApiHost.ReadAsync(destroyed)).GetProperty("wantedState").GetString());
        }

        Assert.Equal(1, (await host.WorkAsync(EnvironmentsApiHost.TenantA)).Destroyed);
        Assert.Single(host.Engine.Destroyed);
    }

    [Fact]
    [Trait("requirement", "E6")]
    public async Task E6_X1_an_administrator_stops_and_starts_an_environment_with_the_version_of_the_record()
    {
        await using var host = new EnvironmentsApiHost();
        using var client = host.Client(EnvironmentsApiHost.AdminA, EnvironmentsApiHost.TenantA);
        var (id, _) = await CreateAsync(host, EnvironmentsApiHost.AdminA, EnvironmentsApiHost.TenantA);
        await host.WorkAsync(EnvironmentsApiHost.TenantA);
        var row = new Uri($"/api/v1/environments/{id}", UriKind.Relative);
        using (var read = await client.GetAsync(row))
        {
            Assert.Equal("running", (await EnvironmentsApiHost.ReadAsync(read)).GetProperty("wantedState").GetString());
        }

        async Task<(HttpStatusCode Status, System.Text.Json.JsonElement Json, string? ETag)> PostAsync(string action, string ifMatch, object? body = null)
        {
            using var request = new HttpRequestMessage(HttpMethod.Post, new Uri($"/api/v1/environments/{id}/{action}", UriKind.Relative));
            request.Headers.TryAddWithoutValidation("If-Match", ifMatch);
            if (body is not null)
            {
                request.Content = EnvironmentsApiHost.Json(body);
            }

            using var response = await client.SendAsync(request);
            var json = response.Content.Headers.ContentLength == 0 ? default : await EnvironmentsApiHost.ReadAsync(response);
            return (response.StatusCode, json, response.Headers.ETag?.Tag);
        }

        Assert.Equal(HttpStatusCode.PreconditionFailed, (await PostAsync("stop", "\"stale\"")).Status);

        string etag;
        using (var read = await client.GetAsync(row))
        {
            etag = read.Headers.ETag!.Tag;
        }

        var stop = await PostAsync("stop", etag);
        Assert.Equal(HttpStatusCode.OK, stop.Status);
        Assert.Equal("stopped", stop.Json.GetProperty("wantedState").GetString());
        Assert.True(stop.Json.TryGetProperty("stoppedAt", out var stoppedAt) && stoppedAt.ValueKind != System.Text.Json.JsonValueKind.Null);
        Assert.Equal(1, (await host.WorkAsync(EnvironmentsApiHost.TenantA)).Stopped);
        Assert.Single(host.Engine.Stopped);

        using (var read = await client.GetAsync(row))
        {
            var json = await EnvironmentsApiHost.ReadAsync(read);
            Assert.Equal("stopped", json.GetProperty("observedState").GetString());
            etag = read.Headers.ETag!.Tag;
        }

        var start = await PostAsync("start", etag, new Dictionary<string, object?>());
        Assert.Equal(HttpStatusCode.OK, start.Status);
        Assert.Equal("running", start.Json.GetProperty("wantedState").GetString());
        Assert.Equal("start", start.Json.GetProperty("lastDeployment").GetProperty("reason").GetString());
        Assert.Equal(1, (await host.WorkAsync(EnvironmentsApiHost.TenantA)).Deployed);
    }

    [Fact]
    [Trait("requirement", "E5")]
    public async Task E5_the_owner_sees_the_expiry_with_the_workdays_left_and_extends_it_with_the_version_of_the_record()
    {
        await using var host = new EnvironmentsApiHost();
        using var client = host.Client(EnvironmentsApiHost.AdminA, EnvironmentsApiHost.TenantA);
        var (id, etag) = await CreateAsync(host, EnvironmentsApiHost.AdminA, EnvironmentsApiHost.TenantA);
        var row = new Uri($"/api/v1/environments/{id}", UriKind.Relative);
        using (var read = await client.GetAsync(row))
        {
            var json = await EnvironmentsApiHost.ReadAsync(read);
            Assert.True(json.GetProperty("workdaysLeft").GetInt32() is 2 or 3);
            Assert.True(json.GetProperty("expiresAt").GetDateTimeOffset() > DateTimeOffset.UtcNow);
            etag = read.Headers.ETag!.Tag;
        }

        using (var stale = new HttpRequestMessage(HttpMethod.Post, new Uri($"/api/v1/environments/{id}/extend", UriKind.Relative)) { Content = EnvironmentsApiHost.Json(new Dictionary<string, object?> { ["workdays"] = 2 }) })
        {
            stale.Headers.TryAddWithoutValidation("If-Match", "\"stale\"");
            using var refused = await client.SendAsync(stale);
            Assert.Equal(HttpStatusCode.PreconditionFailed, refused.StatusCode);
        }

        using (var extend = new HttpRequestMessage(HttpMethod.Post, new Uri($"/api/v1/environments/{id}/extend", UriKind.Relative)) { Content = EnvironmentsApiHost.Json(new Dictionary<string, object?> { ["workdays"] = 2 }) })
        {
            extend.Headers.TryAddWithoutValidation("If-Match", etag);
            using var extended = await client.SendAsync(extend);
            Assert.Equal(HttpStatusCode.OK, extended.StatusCode);
            Assert.True((await EnvironmentsApiHost.ReadAsync(extended)).GetProperty("workdaysLeft").GetInt32() is 4 or 5);
            etag = extended.Headers.ETag!.Tag;
        }

        using (var tooFar = new HttpRequestMessage(HttpMethod.Post, new Uri($"/api/v1/environments/{id}/extend", UriKind.Relative)) { Content = EnvironmentsApiHost.Json(new Dictionary<string, object?> { ["workdays"] = 9 }) })
        {
            tooFar.Headers.TryAddWithoutValidation("If-Match", etag);
            using var refused = await client.SendAsync(tooFar);
            Assert.Equal(HttpStatusCode.UnprocessableEntity, refused.StatusCode);
        }
    }

    [Fact]
    [Trait("requirement", "E9")]
    public async Task E9_a_kept_environment_shows_no_expiry_but_the_reason_and_gets_an_expiry_again_when_released()
    {
        await using var host = new EnvironmentsApiHost();
        using var client = host.Client(EnvironmentsApiHost.AdminA, EnvironmentsApiHost.TenantA);
        var (id, etag) = await CreateAsync(host, EnvironmentsApiHost.AdminA, EnvironmentsApiHost.TenantA);

        async Task<(HttpStatusCode Status, System.Text.Json.JsonElement Json, string? ETag)> PostAsync(string operation, string? ifMatch, Dictionary<string, object?>? body = null)
        {
            using var request = new HttpRequestMessage(HttpMethod.Post, new Uri($"/api/v1/environments/{id}/{operation}", UriKind.Relative));
            request.Content = body is null ? null : EnvironmentsApiHost.Json(body);
            request.Headers.TryAddWithoutValidation("If-Match", ifMatch);
            using var response = await client.SendAsync(request);
            return (response.StatusCode, await EnvironmentsApiHost.ReadAsync(response), response.Headers.ETag?.Tag);
        }

        Assert.Equal(HttpStatusCode.PreconditionFailed, (await PostAsync("keep", "\"stale\"", new() { ["reason"] = "Project" })).Status);

        var kept = await PostAsync("keep", etag, new() { ["reason"] = "Project" });
        Assert.Equal(HttpStatusCode.OK, kept.Status);
        Assert.Equal("Project", kept.Json.GetProperty("keptReason").GetString());
        Assert.Equal(System.Text.Json.JsonValueKind.Null, kept.Json.GetProperty("expiresAt").ValueKind);
        Assert.Equal(System.Text.Json.JsonValueKind.Null, kept.Json.GetProperty("workdaysLeft").ValueKind);

        var released = await PostAsync("release", kept.ETag);
        Assert.Equal(HttpStatusCode.OK, released.Status);
        Assert.Equal(System.Text.Json.JsonValueKind.Null, released.Json.GetProperty("keptAt").ValueKind);
        Assert.True(released.Json.GetProperty("expiresAt").GetDateTimeOffset() > DateTimeOffset.UtcNow);
    }

    [Fact]
    public async Task D2_the_log_of_a_deployment_is_read_with_the_read_permission_and_is_not_found_for_another_tenant_or_another_deployment()
    {
        await using var host = new EnvironmentsApiHost();
        var (id, _) = await CreateAsync(host, EnvironmentsApiHost.AdminA, EnvironmentsApiHost.TenantA);
        await host.WorkAsync(EnvironmentsApiHost.TenantA);
        using var a = host.Client(EnvironmentsApiHost.AdminA, EnvironmentsApiHost.TenantA);
        Guid deploymentId;
        using (var deployments = await a.GetAsync(new Uri($"/api/v1/environments/{id}/deployments", UriKind.Relative)))
        {
            deploymentId = (await EnvironmentsApiHost.ReadAsync(deployments)).GetProperty("items")[0].GetProperty("id").GetGuid();
        }

        var log = new Uri($"/api/v1/environments/{id}/deployments/{deploymentId}/log", UriKind.Relative);
        using (var read = await a.GetAsync(log))
        {
            Assert.Equal(HttpStatusCode.OK, read.StatusCode);
            Assert.True((await EnvironmentsApiHost.ReadAsync(read)).TryGetProperty("logTail", out _));
        }

        using (var other = await a.GetAsync(new Uri($"/api/v1/environments/{id}/deployments/{Guid.NewGuid()}/log", UriKind.Relative)))
        {
            Assert.Equal(HttpStatusCode.NotFound, other.StatusCode);
        }

        using var b = host.Client(EnvironmentsApiHost.AdminB, EnvironmentsApiHost.TenantB);
        using var foreign = await b.GetAsync(log);
        Assert.Equal(HttpStatusCode.NotFound, foreign.StatusCode);
    }

    [Fact]
    public async Task Tenant_B_can_neither_read_list_nor_destroy_an_environment_of_tenant_A()
    {
        await using var host = new EnvironmentsApiHost();
        var (id, _) = await CreateAsync(host, EnvironmentsApiHost.AdminA, EnvironmentsApiHost.TenantA);
        var row = new Uri($"/api/v1/environments/{id}", UriKind.Relative);
        using var b = host.Client(EnvironmentsApiHost.AdminB, EnvironmentsApiHost.TenantB);
        using (var read = await b.GetAsync(row))
        {
            Assert.Equal(HttpStatusCode.NotFound, read.StatusCode);
        }

        using (var list = await b.GetAsync(Environments))
        {
            Assert.Equal(HttpStatusCode.OK, list.StatusCode);
            Assert.Equal(0, (await EnvironmentsApiHost.ReadAsync(list)).GetProperty("items").GetArrayLength());
        }

        using var destroy = new HttpRequestMessage(HttpMethod.Post, new Uri($"/api/v1/environments/{id}/destroy", UriKind.Relative));
        destroy.Headers.TryAddWithoutValidation("If-Match", "*");
        using var destroyed = await b.SendAsync(destroy);
        Assert.Equal(HttpStatusCode.NotFound, destroyed.StatusCode);
    }

    [Fact]
    public async Task D9_the_preview_with_other_refs_is_a_read_that_needs_the_preview_permission_and_stores_nothing()
    {
        await using var host = new EnvironmentsApiHost();
        var (id, _) = await CreateAsync(host, EnvironmentsApiHost.AdminA, EnvironmentsApiHost.TenantA);
        await host.WorkAsync(EnvironmentsApiHost.TenantA);
        var preview = new Uri($"/api/v1/environments/{id}/preview", UriKind.Relative);
        var body = new Dictionary<string, object?> { ["components"] = new[] { new Dictionary<string, object?> { ["component"] = "api", ["branch"] = "feature/x" } } };
        using (var admin = host.Client(EnvironmentsApiHost.AdminA, EnvironmentsApiHost.TenantA))
        {
            using var read = await admin.PostAsync(preview, EnvironmentsApiHost.Json(body));
            Assert.Equal(HttpStatusCode.OK, read.StatusCode);
            var json = await EnvironmentsApiHost.ReadAsync(read);
            Assert.Contains("api", json.GetProperty("compose").GetString(), StringComparison.Ordinal);
            Assert.Equal("feature/x", json.GetProperty("slots").EnumerateArray().Single(static s => s.GetProperty("component").GetString() == "api").GetProperty("branch").GetString());
        }

        using var noRole = host.Client(EnvironmentsApiHost.NoRoleA, EnvironmentsApiHost.TenantA);
        using var refused = await noRole.PostAsync(preview, EnvironmentsApiHost.Json(body));
        Assert.Equal(HttpStatusCode.Forbidden, refused.StatusCode);
        using var other = host.Client(EnvironmentsApiHost.AdminB, EnvironmentsApiHost.TenantB);
        using var foreign = await other.PostAsync(preview, EnvironmentsApiHost.Json(body));
        Assert.Equal(HttpStatusCode.NotFound, foreign.StatusCode);
    }

    [Fact]
    public async Task M1_the_engine_report_is_empty_before_the_first_run_and_is_refused_without_its_permission()
    {
        await using var host = new EnvironmentsApiHost();
        var report = new Uri("/api/v1/environment-engine-report", UriKind.Relative);
        using (var admin = host.Client(EnvironmentsApiHost.AdminA, EnvironmentsApiHost.TenantA))
        using (var read = await admin.GetAsync(report))
        {
            Assert.Equal(HttpStatusCode.OK, read.StatusCode);
            var json = await EnvironmentsApiHost.ReadAsync(read);
            Assert.Equal(System.Text.Json.JsonValueKind.Null, json.GetProperty("ranAt").ValueKind);
            Assert.Equal(0, json.GetProperty("onlyInEngine").GetArrayLength());
        }

        using var noRole = host.Client(EnvironmentsApiHost.NoRoleA, EnvironmentsApiHost.TenantA);
        using var refused = await noRole.GetAsync(report);
        Assert.Equal(HttpStatusCode.Forbidden, refused.StatusCode);
    }

    [Fact]
    [Trait("requirement", "M4")]
    public async Task M4_the_engine_connection_test_answers_with_a_code_never_the_engine_text_and_needs_its_permission()
    {
        await using var host = new EnvironmentsApiHost();
        var test = new Uri("/api/v1/environment-engine/test-connection", UriKind.Relative);
        using (var admin = host.Client(EnvironmentsApiHost.AdminA, EnvironmentsApiHost.TenantA))
        {
            using var ok = await admin.PostAsync(test, null);
            Assert.Equal(HttpStatusCode.OK, ok.StatusCode);
            var json = await EnvironmentsApiHost.ReadAsync(ok);
            Assert.True(json.GetProperty("success").GetBoolean());
            Assert.Equal(host.Engine.Disks.Count, json.GetProperty("disks").GetInt32());

            host.Engine.DisksFailure = new Application.Engine.EngineException("Environments.Engine.Unauthorised", "secret text of the engine");
            using var failed = await admin.PostAsync(test, null);
            Assert.Equal(HttpStatusCode.OK, failed.StatusCode);
            var text = await failed.Content.ReadAsStringAsync();
            Assert.Contains("Environments.Engine.Unauthorised", text, StringComparison.Ordinal);
            Assert.DoesNotContain("secret text", text, StringComparison.Ordinal);
        }

        using var noRole = host.Client(EnvironmentsApiHost.NoRoleA, EnvironmentsApiHost.TenantA);
        using var refused = await noRole.PostAsync(test, null);
        Assert.Equal(HttpStatusCode.Forbidden, refused.StatusCode);
    }

    [Fact]
    public async Task A_person_without_the_permission_is_refused()
    {
        await using var host = new EnvironmentsApiHost();
        using var client = host.Client(EnvironmentsApiHost.NoRoleA, EnvironmentsApiHost.TenantA);
        using (var list = await client.GetAsync(Environments))
        {
            Assert.Equal(HttpStatusCode.Forbidden, list.StatusCode);
        }

        using var request = new HttpRequestMessage(HttpMethod.Post, Environments) { Content = EnvironmentsApiHost.Json(Body()) };
        request.Headers.Add("Idempotency-Key", Guid.NewGuid().ToString());
        using var create = await client.SendAsync(request);
        Assert.Equal(HttpStatusCode.Forbidden, create.StatusCode);
    }
}
