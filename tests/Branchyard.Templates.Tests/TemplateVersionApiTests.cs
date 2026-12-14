using System;
using System.Collections.Generic;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Text.Json;
using System.Threading.Tasks;

namespace Branchyard.Templates.Tests;

/// <summary>The operations of versions over HTTP: tenants, permissions, the version token of a draft (PRD V1, V2, X1) and the shape of the answer.</summary>
public sealed class TemplateVersionApiTests
{
    private const string Text = """
        database: { engine: sqlserver, name: "shop_{{env}}" }
        components:
          migrator: { once: true, project: acme/shop-migrator }
          api: { after: migrator, project: acme/shop-api, port: 8080, expose: true, memory: 1g, env: { A: "{{database.connectionString}}" } }
        """;

    private const string Broken = "database: none\ncomponents:\n  api: { image: nginx }";

    private static async Task<string> TemplateAsync(HttpClient client, params string[] hostNames)
    {
        using var response = await client.PostAsync(new Uri("/api/v1/templates", UriKind.Relative), TemplatesApiHost.Json(new Dictionary<string, object?> { ["name"] = "Web shop " + Guid.NewGuid().ToString("N")[..6], ["hostNames"] = hostNames }));
        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        return (await TemplatesApiHost.ReadAsync(response)).GetProperty("id").GetString()!;
    }

    private static async Task<(HttpStatusCode Status, JsonElement Body, string? ETag)> SendAsync(HttpClient client, HttpMethod method, string path, object? body = null, string? ifMatch = null)
    {
        using var request = new HttpRequestMessage(method, new Uri(path, UriKind.Relative));
        if (body is not null)
        {
            request.Content = TemplatesApiHost.Json(body);
        }

        if (ifMatch is not null)
        {
            request.Headers.TryAddWithoutValidation("If-Match", ifMatch);
        }

        using var response = await client.SendAsync(request);
        var text = await response.Content.ReadAsStringAsync();
        var json = text.Length == 0 ? default : JsonDocument.Parse(text).RootElement.Clone();
        return (response.StatusCode, json, response.Headers.ETag?.Tag);
    }

    private static Dictionary<string, object?> Create(string text) => new() { ["text"] = text };

    [Fact]
    [Trait("requirement", "V1")]
    public async Task A_draft_is_created_with_its_text_errors_and_components_and_read_back()
    {
        await using var host = new TemplatesApiHost();
        using var client = host.Client(TemplatesApiHost.AdminA, TemplatesApiHost.TenantA);
        var template = await TemplateAsync(client, "shopa", "shopb");

        var (status, body, etag) = await SendAsync(client, HttpMethod.Post, $"/api/v1/templates/{template}/versions", Create(Text));

        Assert.Equal(HttpStatusCode.Created, status);
        Assert.NotNull(etag);
        Assert.Equal("draft", body.GetProperty("state").GetString());
        Assert.Equal(JsonValueKind.Null, body.GetProperty("number").ValueKind);
        Assert.Equal(Text, body.GetProperty("text").GetString());
        Assert.Equal(0, body.GetProperty("errors").GetArrayLength());
        Assert.Equal("sqlserver", body.GetProperty("databaseEngine").GetString());
        var components = body.GetProperty("components").EnumerateArray().ToList();
        Assert.Equal(["migrator", "api"], components.Select(static c => c.GetProperty("name").GetString()));
        Assert.Equal(["migrator"], components[1].GetProperty("after").EnumerateArray().Select(static e => e.GetString()));
        Assert.Equal(1024, components[1].GetProperty("memoryLimitMb").GetInt32());
        Assert.Equal("A", components[1].GetProperty("env")[0].GetProperty("name").GetString());

        var id = body.GetProperty("id").GetString();
        var (readStatus, read, readTag) = await SendAsync(client, HttpMethod.Get, $"/api/v1/template-versions/{id}");

        Assert.Equal(HttpStatusCode.OK, readStatus);
        Assert.Equal(etag, readTag);
        Assert.Equal(Text, read.GetProperty("text").GetString());
    }

    [Fact]
    [Trait("requirement", "V1")]
    public async Task A_draft_with_errors_is_saved_and_every_error_has_its_path()
    {
        await using var host = new TemplatesApiHost();
        using var client = host.Client(TemplatesApiHost.AdminA, TemplatesApiHost.TenantA);
        var template = await TemplateAsync(client, "shopa");

        var (status, body, _) = await SendAsync(client, HttpMethod.Post, $"/api/v1/templates/{template}/versions", Create(Broken));

        Assert.Equal(HttpStatusCode.Created, status);
        Assert.True(body.GetProperty("errorCount").GetInt32() > 0);
        Assert.Contains(body.GetProperty("errors").EnumerateArray(), static e => e.GetProperty("path").GetString() == "components.api.image");
        Assert.Equal(0, body.GetProperty("components").GetArrayLength());
    }

    [Fact]
    [Trait("requirement", "V2")]
    public async Task A_second_draft_is_refused_with_DraftExists()
    {
        await using var host = new TemplatesApiHost();
        using var client = host.Client(TemplatesApiHost.AdminA, TemplatesApiHost.TenantA);
        var template = await TemplateAsync(client, "shopa");
        await SendAsync(client, HttpMethod.Post, $"/api/v1/templates/{template}/versions", Create(Text));

        var (status, body, _) = await SendAsync(client, HttpMethod.Post, $"/api/v1/templates/{template}/versions", Create(Text));

        Assert.Equal(HttpStatusCode.Conflict, status);
        Assert.Contains("DraftExists", body.ToString(), StringComparison.Ordinal);
    }

    [Fact]
    [Trait("requirement", "X1")]
    public async Task The_second_of_two_editors_is_refused_not_merged()
    {
        await using var host = new TemplatesApiHost();
        using var client = host.Client(TemplatesApiHost.AdminA, TemplatesApiHost.TenantA);
        var template = await TemplateAsync(client, "shopa");
        var (_, created, etag) = await SendAsync(client, HttpMethod.Post, $"/api/v1/templates/{template}/versions", Create(Text));
        var path = $"/api/v1/template-versions/{created.GetProperty("id").GetString()}";

        var (first, firstBody, firstTag) = await SendAsync(client, HttpMethod.Put, path, Create(Broken), etag);
        var (second, _, _) = await SendAsync(client, HttpMethod.Put, path, Create(Text), etag);
        var (missing, _, _) = await SendAsync(client, HttpMethod.Put, path, Create(Text));

        Assert.Equal(HttpStatusCode.OK, first);
        Assert.NotEqual(etag, firstTag);
        Assert.Equal(Broken, firstBody.GetProperty("text").GetString());
        Assert.Equal(HttpStatusCode.PreconditionFailed, second);
        Assert.Equal(HttpStatusCode.PreconditionRequired, missing);
        var (_, read, _) = await SendAsync(client, HttpMethod.Get, path);
        Assert.Equal(Broken, read.GetProperty("text").GetString());
    }

    [Fact]
    [Trait("requirement", "V2")]
    public async Task Replacing_the_text_replaces_the_components_and_the_draft_can_then_be_discarded()
    {
        await using var host = new TemplatesApiHost();
        using var client = host.Client(TemplatesApiHost.AdminA, TemplatesApiHost.TenantA);
        var template = await TemplateAsync(client, "shopa");
        var (_, created, etag) = await SendAsync(client, HttpMethod.Post, $"/api/v1/templates/{template}/versions", Create(Text));
        var path = $"/api/v1/template-versions/{created.GetProperty("id").GetString()}";
        var other = Text.Replace("shop-api", "shop-api2", StringComparison.Ordinal);

        var (status, body, tag) = await SendAsync(client, HttpMethod.Put, path, Create(other), etag);

        Assert.Equal(HttpStatusCode.OK, status);
        Assert.Equal("acme/shop-api2", body.GetProperty("components")[1].GetProperty("projectKey").GetString());
        Assert.Equal(2, body.GetProperty("components").GetArrayLength());

        var (discard, _, _) = await SendAsync(client, HttpMethod.Delete, path, ifMatch: tag);
        var (gone, _, _) = await SendAsync(client, HttpMethod.Get, path);
        var (again, _, _) = await SendAsync(client, HttpMethod.Post, $"/api/v1/templates/{template}/versions", Create(Text));

        Assert.Equal(HttpStatusCode.NoContent, discard);
        Assert.Equal(HttpStatusCode.NotFound, gone);
        Assert.Equal(HttpStatusCode.Created, again);
    }

    [Fact]
    [Trait("requirement", "V2")]
    public async Task The_versions_of_a_template_are_listed()
    {
        await using var host = new TemplatesApiHost();
        using var client = host.Client(TemplatesApiHost.AdminA, TemplatesApiHost.TenantA);
        var template = await TemplateAsync(client, "shopa");
        await SendAsync(client, HttpMethod.Post, $"/api/v1/templates/{template}/versions", Create(Text));

        var (status, body, _) = await SendAsync(client, HttpMethod.Get, $"/api/v1/templates/{template}/versions");

        Assert.Equal(HttpStatusCode.OK, status);
        var item = Assert.Single(body.GetProperty("items").EnumerateArray());
        Assert.Equal("draft", item.GetProperty("state").GetString());
        Assert.False(item.TryGetProperty("text", out _));
    }

    [Fact]
    [Trait("requirement", "T2")]
    public async Task A_deactivated_template_accepts_no_new_draft()
    {
        await using var host = new TemplatesApiHost();
        using var client = host.Client(TemplatesApiHost.AdminA, TemplatesApiHost.TenantA);
        var template = await TemplateAsync(client, "shopa");
        var (_, current, tag) = await SendAsync(client, HttpMethod.Get, $"/api/v1/templates/{template}");
        Assert.Equal(HttpStatusCode.OK, (await SendAsync(client, HttpMethod.Post, $"/api/v1/templates/{template}/deactivate", ifMatch: tag)).Status);
        Assert.Equal("shopa", current.GetProperty("hostNames")[0].GetString());

        var (status, body, _) = await SendAsync(client, HttpMethod.Post, $"/api/v1/templates/{template}/versions", Create(Text));

        Assert.Equal(HttpStatusCode.Conflict, status);
        Assert.Contains("Deactivated", body.ToString(), StringComparison.Ordinal);
    }

    [Fact]
    public async Task Tenant_B_can_neither_read_list_nor_change_a_version_of_tenant_A()
    {
        await using var host = new TemplatesApiHost();
        using var a = host.Client(TemplatesApiHost.AdminA, TemplatesApiHost.TenantA);
        var template = await TemplateAsync(a, "shopa");
        var (_, created, etag) = await SendAsync(a, HttpMethod.Post, $"/api/v1/templates/{template}/versions", Create(Text));
        var path = $"/api/v1/template-versions/{created.GetProperty("id").GetString()}";
        using var b = host.Client(TemplatesApiHost.AdminB, TemplatesApiHost.TenantB);

        Assert.Equal(HttpStatusCode.NotFound, (await SendAsync(b, HttpMethod.Get, path)).Status);
        Assert.Equal(HttpStatusCode.NotFound, (await SendAsync(b, HttpMethod.Get, $"/api/v1/templates/{template}/versions")).Status);
        Assert.Equal(HttpStatusCode.NotFound, (await SendAsync(b, HttpMethod.Put, path, Create(Broken), etag)).Status);
        Assert.Equal(HttpStatusCode.NotFound, (await SendAsync(b, HttpMethod.Delete, path, ifMatch: etag)).Status);
        Assert.Equal(HttpStatusCode.NotFound, (await SendAsync(b, HttpMethod.Post, $"/api/v1/templates/{template}/versions", Create(Text))).Status);
    }

    [Fact]
    public async Task A_person_without_the_permission_is_refused()
    {
        await using var host = new TemplatesApiHost();
        using var admin = host.Client(TemplatesApiHost.AdminA, TemplatesApiHost.TenantA);
        var template = await TemplateAsync(admin, "shopa");
        var (_, created, etag) = await SendAsync(admin, HttpMethod.Post, $"/api/v1/templates/{template}/versions", Create(Text));
        var path = $"/api/v1/template-versions/{created.GetProperty("id").GetString()}";
        using var nobody = host.Client(TemplatesApiHost.NoRoleA, TemplatesApiHost.TenantA);

        Assert.Equal(HttpStatusCode.Forbidden, (await SendAsync(nobody, HttpMethod.Get, path)).Status);
        Assert.Equal(HttpStatusCode.Forbidden, (await SendAsync(nobody, HttpMethod.Get, $"/api/v1/templates/{template}/versions")).Status);
        Assert.Equal(HttpStatusCode.Forbidden, (await SendAsync(nobody, HttpMethod.Post, $"/api/v1/templates/{template}/versions", Create(Text))).Status);
        Assert.Equal(HttpStatusCode.Forbidden, (await SendAsync(nobody, HttpMethod.Put, path, Create(Text), etag)).Status);
        Assert.Equal(HttpStatusCode.Forbidden, (await SendAsync(nobody, HttpMethod.Delete, path, ifMatch: etag)).Status);
    }

    [Fact]
    [Trait("requirement", "V1")]
    public async Task A_request_with_neither_text_nor_copy_is_a_validation_error()
    {
        await using var host = new TemplatesApiHost();
        using var client = host.Client(TemplatesApiHost.AdminA, TemplatesApiHost.TenantA);
        var template = await TemplateAsync(client, "shopa");

        var (status, _, _) = await SendAsync(client, HttpMethod.Post, $"/api/v1/templates/{template}/versions", new Dictionary<string, object?>());

        Assert.Equal(HttpStatusCode.BadRequest, status);
    }

    [Fact]
    [Trait("requirement", "V1")]
    public async Task The_json_name_of_the_copy_is_copyFromVersionId()
    {
        await using var host = new TemplatesApiHost();
        using var client = host.Client(TemplatesApiHost.AdminA, TemplatesApiHost.TenantA);
        var template = await TemplateAsync(client, "shopa");

        // A copy of a version that does not exist is the same 404 as any other missing id.
        var (status, _, _) = await SendAsync(client, HttpMethod.Post, $"/api/v1/templates/{template}/versions", new Dictionary<string, object?> { ["copyFromVersionId"] = Guid.NewGuid() });

        Assert.Equal(HttpStatusCode.NotFound, status);
    }

    [Fact]
    [Trait("requirement", "V3")]
    public async Task A_draft_is_published_with_a_number_a_digest_and_its_projects_and_then_retired()
    {
        await using var host = new TemplatesApiHost();
        using var client = host.Client(TemplatesApiHost.AdminA, TemplatesApiHost.TenantA);
        var template = await TemplateAsync(client, "shopa");
        var (_, created, etag) = await SendAsync(client, HttpMethod.Post, $"/api/v1/templates/{template}/versions", Create(Text));
        var path = $"/api/v1/template-versions/{created.GetProperty("id").GetString()}";

        var (status, body, tag) = await SendAsync(client, HttpMethod.Post, path + "/publish", ifMatch: etag);

        Assert.Equal(HttpStatusCode.OK, status);
        Assert.Equal("published", body.GetProperty("state").GetString());
        Assert.Equal(1, body.GetProperty("number").GetInt32());
        Assert.Equal(64, body.GetProperty("digest").GetString()!.Length);
        Assert.All(body.GetProperty("components").EnumerateArray(), static c => Assert.NotEqual(JsonValueKind.Null, c.GetProperty("projectId").ValueKind));
        Assert.NotEqual(etag, tag);

        // Frozen: the text cannot change, the version cannot be discarded, publishing again is refused.
        Assert.Equal(HttpStatusCode.Conflict, (await SendAsync(client, HttpMethod.Put, path, Create(Broken), tag)).Status);
        Assert.Equal(HttpStatusCode.Conflict, (await SendAsync(client, HttpMethod.Delete, path, ifMatch: tag)).Status);
        Assert.Equal(HttpStatusCode.Conflict, (await SendAsync(client, HttpMethod.Post, path + "/publish", ifMatch: tag)).Status);

        var (retired, retiredBody, _) = await SendAsync(client, HttpMethod.Post, path + "/retire", ifMatch: tag);
        Assert.Equal(HttpStatusCode.OK, retired);
        Assert.Equal("retired", retiredBody.GetProperty("state").GetString());

        // A new draft can then start from it, and publishing that one gives number 2.
        var (_, next, nextTag) = await SendAsync(client, HttpMethod.Post, $"/api/v1/templates/{template}/versions", new Dictionary<string, object?> { ["copyFromVersionId"] = created.GetProperty("id").GetString() });
        var (_, second, _) = await SendAsync(client, HttpMethod.Post, $"/api/v1/template-versions/{next.GetProperty("id").GetString()}/publish", ifMatch: nextTag);
        Assert.Equal(2, second.GetProperty("number").GetInt32());
        Assert.Equal(body.GetProperty("digest").GetString(), second.GetProperty("digest").GetString());
    }

    [Fact]
    [Trait("requirement", "C3")]
    public async Task A_repository_that_does_not_resolve_refuses_the_publish_with_the_path_of_the_setting()
    {
        await using var host = new TemplatesApiHost();
        using var client = host.Client(TemplatesApiHost.AdminA, TemplatesApiHost.TenantA);
        var template = await TemplateAsync(client, "shopa");
        var (_, created, etag) = await SendAsync(client, HttpMethod.Post, $"/api/v1/templates/{template}/versions", Create(Text.Replace("acme/shop-api", "acme/unknown", StringComparison.Ordinal)));

        var (status, body, _) = await SendAsync(client, HttpMethod.Post, $"/api/v1/template-versions/{created.GetProperty("id").GetString()}/publish", ifMatch: etag);

        Assert.Equal(HttpStatusCode.BadRequest, status);
        Assert.Contains("Templates.Publish.ProjectNotFound", body.ToString(), StringComparison.Ordinal);
        Assert.Contains("/components/api/project", body.ToString(), StringComparison.Ordinal);
    }

    [Fact]
    [Trait("requirement", "V3")]
    public async Task Publishing_and_retiring_need_their_own_permissions_the_version_token_and_the_right_tenant()
    {
        await using var host = new TemplatesApiHost();
        using var admin = host.Client(TemplatesApiHost.AdminA, TemplatesApiHost.TenantA);
        var template = await TemplateAsync(admin, "shopa");
        var (_, created, etag) = await SendAsync(admin, HttpMethod.Post, $"/api/v1/templates/{template}/versions", Create(Text));
        var path = $"/api/v1/template-versions/{created.GetProperty("id").GetString()}";
        using var nobody = host.Client(TemplatesApiHost.NoRoleA, TemplatesApiHost.TenantA);
        using var other = host.Client(TemplatesApiHost.AdminB, TemplatesApiHost.TenantB);

        Assert.Equal(HttpStatusCode.Forbidden, (await SendAsync(nobody, HttpMethod.Post, path + "/publish", ifMatch: etag)).Status);
        Assert.Equal(HttpStatusCode.Forbidden, (await SendAsync(nobody, HttpMethod.Post, path + "/retire", ifMatch: etag)).Status);
        Assert.Equal(HttpStatusCode.NotFound, (await SendAsync(other, HttpMethod.Post, path + "/publish", ifMatch: etag)).Status);
        Assert.Equal(HttpStatusCode.PreconditionRequired, (await SendAsync(admin, HttpMethod.Post, path + "/publish")).Status);
        Assert.Equal(HttpStatusCode.PreconditionFailed, (await SendAsync(admin, HttpMethod.Post, path + "/publish", ifMatch: "\"stale\"")).Status);
        Assert.Equal(HttpStatusCode.Conflict, (await SendAsync(admin, HttpMethod.Post, path + "/retire", ifMatch: etag)).Status);
    }
}
