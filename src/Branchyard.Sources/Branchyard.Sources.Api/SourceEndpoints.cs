using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json.Serialization;
using System.Threading.Tasks;
using Branchyard.Sources.Application;
using Branchyard.Sources.Domain;
using Eolent.Kernel.AspNetCore;
using Eolent.Kernel.Errors;
using Eolent.Kernel.Manifests;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;

namespace Branchyard.Sources.Api;

/// <summary>A source as the API shows it. The password is never in it: <c>hasCredential</c> and <c>credentialSetAt</c> say whether and when one was set (PRD S1, S5).</summary>
public sealed record SourceResponse(Guid Id, string Kind, string Name, string BaseUrl, string AuthScheme, string? Username, string? ServerVersion, bool HasCredential, DateTimeOffset? CredentialSetAt, string Status, DateTimeOffset? LastPolledAt, string LastPollStatus, string? LastPollError, int ConsecutiveFailures, string Version, DateTimeOffset CreatedAt, DateTimeOffset UpdatedAt);

/// <summary>The envelope of a list (spec/api-conventions.md section 5).</summary>
public sealed record SourceListResponse(IReadOnlyList<SourceResponse> Items, string? NextCursor, [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] int? TotalCount = null);

/// <summary>The operations of the code hosts (sources), each declared once with <c>EolentOperation</c>.</summary>
public static class SourceEndpoints
{
    private const string Module = SourcesEndpoints.Module;
    private const string CursorPurpose = "sources-sources";

    private static readonly ListQuerySpec Spec = new()
    {
        Sortable = ["createdAt"],
        DefaultSort = new ListSort("createdAt", Descending: true),
    };

    /// <summary>Maps the operations of the source.</summary>
    public static IEndpointRouteBuilder MapSourceOperations(this IEndpointRouteBuilder endpoints)
    {
        ArgumentNullException.ThrowIfNull(endpoints);
        endpoints.MapGet("/api/v1/sources", (Func<HttpContext, SourceService, ListCursorCodec, Task<IResult>>)ListAsync)
            .RequirePermission("Sources.CodeHosts.Read")
            .EolentOperation(Module, "sourcesSourcesList", Tenancy.TenantScoped, "Source", "The code hosts of the current tenant, newest first.")
            .EolentList(Spec)
            .Produces<SourceListResponse>(StatusCodes.Status200OK);
        endpoints.MapPost("/api/v1/sources", (Func<HttpContext, SourceService, Task<IResult>>)CreateAsync)
            .RequirePermission("Sources.CodeHosts.Create")
            .EolentOperation(Module, "sourcesSourcesCreate", Tenancy.TenantScoped, "Source", "Connect a code host.")
            .Idempotent()
            .Accepts<CreateSource>("application/json")
            .EmitsETag()
            .Produces<SourceResponse>(StatusCodes.Status201Created);
        endpoints.MapGet("/api/v1/sources/{sourceId}", (Func<string, HttpContext, SourceService, Task<IResult>>)GetAsync)
            .RequirePermission("Sources.CodeHosts.Read")
            .EolentOperation(Module, "sourcesSourcesGet", Tenancy.TenantScoped, "Source", "One code host.")
            .EmitsETag()
            .Produces<SourceResponse>(StatusCodes.Status200OK);
        endpoints.MapPatch("/api/v1/sources/{sourceId}", (Func<string, HttpContext, SourceService, Task<IResult>>)UpdateAsync)
            .RequirePermission("Sources.CodeHosts.Update")
            .EolentOperation(Module, "sourcesSourcesUpdate", Tenancy.TenantScoped, "Source", "Change a code host (JSON Merge Patch). Changing the address or the user name clears the credential.")
            .Accepts<UpdateSource>("application/merge-patch+json", "application/json")
            .RequiresIfMatch()
            .EmitsETag()
            .Produces<SourceResponse>(StatusCodes.Status200OK);
        endpoints.MapPost("/api/v1/sources/{sourceId}/deactivate", (Func<string, HttpContext, SourceService, Task<IResult>>)DeactivateAsync)
            .RequirePermission("Sources.CodeHosts.Deactivate")
            .EolentOperation(Module, "sourcesSourcesDeactivate", Tenancy.TenantScoped, "Source", "Switch polling of a code host off.")
            .RequiresIfMatch()
            .EmitsETag()
            .Produces<SourceResponse>(StatusCodes.Status200OK);
        endpoints.MapPost("/api/v1/sources/{sourceId}/reactivate", (Func<string, HttpContext, SourceService, Task<IResult>>)ReactivateAsync)
            .RequirePermission("Sources.CodeHosts.Deactivate")
            .EolentOperation(Module, "sourcesSourcesReactivate", Tenancy.TenantScoped, "Source", "Reactivate a code host: active with a credential, otherwise it needs one.")
            .RequiresIfMatch()
            .EmitsETag()
            .Produces<SourceResponse>(StatusCodes.Status200OK);
        return endpoints;
    }

    private static SourceResponse Show(Source s) => new(s.Id, s.Kind, s.Name, s.BaseUrl, s.AuthScheme, s.Username, s.ServerVersion, s.HasCredential, s.CredentialSetAt, s.Status, s.LastPolledAt, s.LastPollStatus, s.LastPollError, s.ConsecutiveFailures, s.Version, s.CreatedAt, s.UpdatedAt);

    private static async Task<IResult> CreateAsync(HttpContext context, SourceService service)
    {
        var request = await context.Request.ReadFromJsonAsync<CreateSource>(context.RequestAborted).ConfigureAwait(false)
            ?? throw new EolentValidationException([new ValidationItem("Eolent.Validation.Malformed")]);
        var source = await service.CreateAsync(request, context.RequestAborted).ConfigureAwait(false);
        context.Response.SetETag(source);
        return Results.Created($"/api/v1/sources/{source.Id}", Show(source));
    }

    private static async Task<IResult> GetAsync(string sourceId, HttpContext context, SourceService service)
    {
        var source = await service.GetRequiredAsync(EndpointSupport.ParseId(sourceId), context.RequestAborted).ConfigureAwait(false);
        context.Response.SetETag(source);
        return Results.Ok(Show(source));
    }

    private static async Task<IResult> UpdateAsync(string sourceId, HttpContext context, SourceService service)
    {
        var source = await service.GetRequiredAsync(EndpointSupport.ParseId(sourceId), context.RequestAborted).ConfigureAwait(false);

        // The precondition comes before the body is looked at (PRD X1).
        context.Request.CheckIfMatch(source);
        var patch = await EndpointSupport.ReadPatchAsync(context).ConfigureAwait(false);
        var cleared = new HashSet<string>();
        var change = new UpdateSource
        {
            Name = EndpointSupport.ReadText(patch, "name", cleared),
            BaseUrl = EndpointSupport.ReadText(patch, "baseUrl", cleared),
            Username = EndpointSupport.ReadText(patch, "username", cleared),
            Password = EndpointSupport.ReadText(patch, "password", cleared),
            Cleared = cleared,
        };
        await service.UpdateAsync(source, change, context.RequestAborted).ConfigureAwait(false);
        context.Response.SetETag(source);
        return Results.Ok(Show(source));
    }

    private static async Task<IResult> DeactivateAsync(string sourceId, HttpContext context, SourceService service)
    {
        var source = await service.GetRequiredAsync(EndpointSupport.ParseId(sourceId), context.RequestAborted).ConfigureAwait(false);
        context.Request.CheckIfMatch(source);
        await service.DeactivateAsync(source, context.RequestAborted).ConfigureAwait(false);
        context.Response.SetETag(source);
        return Results.Ok(Show(source));
    }

    private static async Task<IResult> ReactivateAsync(string sourceId, HttpContext context, SourceService service)
    {
        var source = await service.GetRequiredAsync(EndpointSupport.ParseId(sourceId), context.RequestAborted).ConfigureAwait(false);
        context.Request.CheckIfMatch(source);
        await service.ReactivateAsync(source, context.RequestAborted).ConfigureAwait(false);
        context.Response.SetETag(source);
        return Results.Ok(Show(source));
    }

    private static async Task<IResult> ListAsync(HttpContext context, SourceService service, ListCursorCodec codec)
    {
        var request = ListQueryParser.Parse(context.Request, Spec);
        EndpointSupport.RequireSort(request, "createdAt");
        var after = EndpointSupport.DecodePosition(codec, CursorPurpose, request);
        int? total = request.IncludeTotal ? await service.CountAsync(context.RequestAborted).ConfigureAwait(false) : null;
        var page = await service.ListAsync(request.Limit, after, context.RequestAborted).ConfigureAwait(false);
        var next = page.HasMore ? EndpointSupport.EncodePosition(codec, CursorPurpose, request, page.Items[^1].CreatedAt, page.Items[^1].Id) : null;
        return Results.Json(new SourceListResponse([.. page.Items.Select(Show)], next, total));
    }
}
