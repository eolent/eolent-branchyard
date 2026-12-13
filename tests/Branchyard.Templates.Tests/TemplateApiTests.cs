using System;
using System.Collections.Generic;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Threading.Tasks;

namespace Branchyard.Templates.Tests;

/// <summary>The operations of the Template over HTTP: a tenant sees and changes only its own rows, and a person without the permission is refused.</summary>
public sealed class TemplateApiTests
{
    // A Template of the tenant, created through the API by its administrator.
    private static async Task<Guid> CreateAsync(TemplatesApiHost host, Guid subject, Guid tenant)
    {
        using var client = host.Client(subject, tenant);
        using var response = await client.PostAsync(new Uri("/api/v1/templates", UriKind.Relative), TemplatesApiHost.Json(new Dictionary<string, object?> { ["name"] = "Sample", ["description"] = "Sample" }));
        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        return (await TemplatesApiHost.ReadAsync(response)).GetProperty("id").GetGuid();
    }

    [Fact]
    public async Task Tenant_B_can_neither_read_list_nor_change_a_template_of_tenant_A()
    {
        await using var host = new TemplatesApiHost();
        var id = await CreateAsync(host, TemplatesApiHost.AdminA, TemplatesApiHost.TenantA);
        var row = new Uri($"/api/v1/templates/{id}", UriKind.Relative);
        using var a = host.Client(TemplatesApiHost.AdminA, TemplatesApiHost.TenantA);
        using (var own = await a.GetAsync(row))
        {
            Assert.Equal(HttpStatusCode.OK, own.StatusCode);
        }

        using var b = host.Client(TemplatesApiHost.AdminB, TemplatesApiHost.TenantB);
        using (var read = await b.GetAsync(row))
        {
            Assert.Equal(HttpStatusCode.NotFound, read.StatusCode);
        }

        using (var list = await b.GetAsync(new Uri("/api/v1/templates", UriKind.Relative)))
        {
            Assert.Equal(HttpStatusCode.OK, list.StatusCode);
            Assert.Equal(0, (await TemplatesApiHost.ReadAsync(list)).GetProperty("items").GetArrayLength());
        }

        using (var change = new HttpRequestMessage(HttpMethod.Patch, row) { Content = TemplatesApiHost.Json(new Dictionary<string, object?>(), "application/merge-patch+json") })
        {
            change.Headers.TryAddWithoutValidation("If-Match", "*");
            using var changed = await b.SendAsync(change);
            Assert.Equal(HttpStatusCode.NotFound, changed.StatusCode);
        }
    }

    [Fact]
    public async Task A_person_without_the_permission_is_refused()
    {
        await using var host = new TemplatesApiHost();
        using var client = host.Client(TemplatesApiHost.NoRoleA, TemplatesApiHost.TenantA);
        using (var list = await client.GetAsync(new Uri("/api/v1/templates", UriKind.Relative)))
        {
            Assert.Equal(HttpStatusCode.Forbidden, list.StatusCode);
        }

        using var create = await client.PostAsync(new Uri("/api/v1/templates", UriKind.Relative), TemplatesApiHost.Json(new Dictionary<string, object?>()));
        Assert.Equal(HttpStatusCode.Forbidden, create.StatusCode);
    }

    private static readonly string[] Pool = ["shopb", "shopc"];
    private static readonly string[] Taken = ["shopz", "shopa"];
    private static readonly string[] Old = ["shopa"];

    // The version is the entity tag of the resource: the header carries it in quotes.
    private static string Quote(string version) => "\"" + version + "\"";

    private static string[] Names(System.Text.Json.JsonElement body) => [.. body.GetProperty("hostNames").EnumerateArray().Select(static e => e.GetString()!)];

    private static async Task<System.Text.Json.JsonElement> PostAsync(HttpClient client, string name, params string[] hostNames)
    {
        using var response = await client.PostAsync(new Uri("/api/v1/templates", UriKind.Relative), TemplatesApiHost.Json(new Dictionary<string, object?> { ["name"] = name, ["hostNames"] = hostNames }));
        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        return await TemplatesApiHost.ReadAsync(response);
    }

    private static HttpRequestMessage Patch(string id, string version, Dictionary<string, object?> body)
    {
        var request = new HttpRequestMessage(HttpMethod.Patch, new Uri($"/api/v1/templates/{id}", UriKind.Relative)) { Content = TemplatesApiHost.Json(body, "application/merge-patch+json") };
        request.Headers.TryAddWithoutValidation("If-Match", Quote(version));
        return request;
    }

    [Fact]
    [Trait("requirement", "K4")]
    public async Task The_pool_is_created_with_the_template_and_replaced_as_a_whole_under_its_version()
    {
        await using var host = new TemplatesApiHost();
        using var client = host.Client(TemplatesApiHost.AdminA, TemplatesApiHost.TenantA);
        var created = await PostAsync(client, "Web shop", "shopa", "shopb");
        Assert.Equal(["shopa", "shopb"], Names(created));
        var id = created.GetProperty("id").GetString()!;
        var version = created.GetProperty("version").GetString()!;

        using (var edit = Patch(id, version, new() { ["hostNames"] = Pool }))
        using (var response = await client.SendAsync(edit))
        {
            Assert.Equal(HttpStatusCode.OK, response.StatusCode);
            var body = await TemplatesApiHost.ReadAsync(response);
            Assert.Equal(Pool, Names(body));
            Assert.NotEqual(version, body.GetProperty("version").GetString());
        }

        // The old version is stale now: the second editor is refused, not merged (PRD X1).
        using var stale = Patch(id, version, new() { ["hostNames"] = Old });
        using var refused = await client.SendAsync(stale);
        Assert.Equal(HttpStatusCode.PreconditionFailed, refused.StatusCode);
    }

    [Fact]
    [Trait("requirement", "C9")]
    public async Task A_host_name_of_another_template_is_refused_with_its_place_in_the_list()
    {
        await using var host = new TemplatesApiHost();
        using var client = host.Client(TemplatesApiHost.AdminA, TemplatesApiHost.TenantA);
        await PostAsync(client, "First", "shopa");
        using var response = await client.PostAsync(new Uri("/api/v1/templates", UriKind.Relative), TemplatesApiHost.Json(new Dictionary<string, object?> { ["name"] = "Second", ["hostNames"] = Taken }));
        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        Assert.Contains("/hostNames/1", await response.Content.ReadAsStringAsync(), StringComparison.Ordinal);
    }

    [Fact]
    [Trait("requirement", "T2")]
    public async Task A_template_is_deactivated_and_reactivated_under_its_version()
    {
        await using var host = new TemplatesApiHost();
        using var client = host.Client(TemplatesApiHost.AdminA, TemplatesApiHost.TenantA);
        var created = await PostAsync(client, "Web shop");
        var id = created.GetProperty("id").GetString()!;

        using var without = await client.PostAsync(new Uri($"/api/v1/templates/{id}/deactivate", UriKind.Relative), null);
        Assert.Equal(HttpStatusCode.PreconditionRequired, without.StatusCode);

        using var deactivate = new HttpRequestMessage(HttpMethod.Post, new Uri($"/api/v1/templates/{id}/deactivate", UriKind.Relative));
        deactivate.Headers.TryAddWithoutValidation("If-Match", Quote(created.GetProperty("version").GetString()!));
        using var off = await client.SendAsync(deactivate);
        Assert.Equal(HttpStatusCode.OK, off.StatusCode);
        var body = await TemplatesApiHost.ReadAsync(off);
        Assert.Equal("deactivated", body.GetProperty("status").GetString());

        using var reactivate = new HttpRequestMessage(HttpMethod.Post, new Uri($"/api/v1/templates/{id}/reactivate", UriKind.Relative));
        reactivate.Headers.TryAddWithoutValidation("If-Match", Quote(body.GetProperty("version").GetString()!));
        using var on = await client.SendAsync(reactivate);
        Assert.Equal("active", (await TemplatesApiHost.ReadAsync(on)).GetProperty("status").GetString());
    }

    [Fact]
    [Trait("requirement", "T1")]
    public async Task A_search_finds_by_name_without_regard_to_case()
    {
        await using var host = new TemplatesApiHost();
        using var client = host.Client(TemplatesApiHost.AdminA, TemplatesApiHost.TenantA);
        await PostAsync(client, "Web shop");
        await PostAsync(client, "Blog");
        using var response = await client.GetAsync(new Uri("/api/v1/templates?q=SHOP", UriKind.Relative));
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal(1, (await TemplatesApiHost.ReadAsync(response)).GetProperty("items").GetArrayLength());
    }

    // FluentValidation's NotEmpty() refuses a string of white space, so a name of spaces never reaches the Trim() of the service.
    [Fact]
    [Trait("requirement", "T1")]
    public async Task A_name_of_white_space_is_refused_on_create_and_on_change()
    {
        await using var host = new TemplatesApiHost();
        using var client = host.Client(TemplatesApiHost.AdminA, TemplatesApiHost.TenantA);
        using (var create = await client.PostAsync(new Uri("/api/v1/templates", UriKind.Relative), TemplatesApiHost.Json(new Dictionary<string, object?> { ["name"] = "   " })))
        {
            Assert.Equal(HttpStatusCode.BadRequest, create.StatusCode);
            Assert.Contains("/name", await create.Content.ReadAsStringAsync(), StringComparison.Ordinal);
        }

        var created = await PostAsync(client, "Web shop");
        using var edit = Patch(created.GetProperty("id").GetString()!, created.GetProperty("version").GetString()!, new() { ["name"] = " \t " });
        using var change = await client.SendAsync(edit);
        Assert.Equal(HttpStatusCode.BadRequest, change.StatusCode);
        Assert.Contains("/name", await change.Content.ReadAsStringAsync(), StringComparison.Ordinal);
    }
}
