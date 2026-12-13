using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json.Serialization;
using System.Threading.Tasks;
using Branchyard.Templates.Application;
using Branchyard.Templates.Domain;
using Eolent.Kernel.AspNetCore;
using Eolent.Kernel.Errors;
using Eolent.Kernel.Manifests;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;

namespace Branchyard.Templates.Api;

/// <summary>A template as the API shows it. <c>version</c> is the concurrency token; the pool is part of it, so an edit of the pool needs the template's version (PRD X1, ERD HostName).</summary>
public sealed record TemplateResponse(Guid Id, string Name, string? Description, string Status, IReadOnlyList<string> HostNames, string Version, DateTimeOffset CreatedAt, DateTimeOffset UpdatedAt);

/// <summary>The envelope of a list (spec/api-conventions.md section 5).</summary>
public sealed record TemplateListResponse(IReadOnlyList<TemplateResponse> Items, string? NextCursor, [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] int? TotalCount = null);

/// <summary>The operations of the templates, each declared once with <c>EolentOperation</c>.</summary>
public static class TemplateEndpoints
{
    private const string Module = TemplatesEndpoints.Module;
    private const string CursorPurpose = "templates-templates";

    private static readonly ListQuerySpec Spec = new()
    {
        Sortable = ["createdAt"],
        DefaultSort = new ListSort("createdAt", Descending: true),
        Searchable = true,
    };

    /// <summary>Maps the operations of the template.</summary>
    public static IEndpointRouteBuilder MapTemplateOperations(this IEndpointRouteBuilder endpoints)
    {
        ArgumentNullException.ThrowIfNull(endpoints);
        endpoints.MapGet("/api/v1/templates", (Func<HttpContext, TemplateService, ListCursorCodec, Task<IResult>>)ListAsync)
            .RequirePermission("Templates.Templates.Read")
            .EolentOperation(Module, "templatesTemplatesList", Tenancy.TenantScoped, "Template", "The templates of the current tenant, newest first, or the ones whose name contains the search text.")
            .EolentList(Spec)
            .Produces<TemplateListResponse>(StatusCodes.Status200OK);
        endpoints.MapPost("/api/v1/templates", (Func<HttpContext, TemplateService, Task<IResult>>)CreateAsync)
            .RequirePermission("Templates.Templates.Create")
            .EolentOperation(Module, "templatesTemplatesCreate", Tenancy.TenantScoped, "Template", "Create a template with its host-name pool.")
            .Idempotent()
            .Accepts<CreateTemplate>("application/json")
            .EmitsETag()
            .Produces<TemplateResponse>(StatusCodes.Status201Created);
        endpoints.MapGet("/api/v1/templates/{templateId}", (Func<string, HttpContext, TemplateService, Task<IResult>>)GetAsync)
            .RequirePermission("Templates.Templates.Read")
            .EolentOperation(Module, "templatesTemplatesGet", Tenancy.TenantScoped, "Template", "One template with its host-name pool.")
            .EmitsETag()
            .Produces<TemplateResponse>(StatusCodes.Status200OK);
        endpoints.MapPatch("/api/v1/templates/{templateId}", (Func<string, HttpContext, TemplateService, Task<IResult>>)UpdateAsync)
            .RequirePermission("Templates.Templates.Update")
            .EolentOperation(Module, "templatesTemplatesUpdate", Tenancy.TenantScoped, "Template", "Change a template (JSON Merge Patch); a pool is replaced as a whole.")
            .Accepts<UpdateTemplate>("application/merge-patch+json", "application/json")
            .RequiresIfMatch()
            .EmitsETag()
            .Produces<TemplateResponse>(StatusCodes.Status200OK);
        endpoints.MapPost("/api/v1/templates/{templateId}/deactivate", (Func<string, HttpContext, TemplateService, Task<IResult>>)DeactivateAsync)
            .RequirePermission("Templates.Templates.Deactivate")
            .EolentOperation(Module, "templatesTemplatesDeactivate", Tenancy.TenantScoped, "Template", "Deactivate a template: it accepts no new version and is offered to no new environment.")
            .RequiresIfMatch()
            .EmitsETag()
            .Produces<TemplateResponse>(StatusCodes.Status200OK);
        endpoints.MapPost("/api/v1/templates/{templateId}/reactivate", (Func<string, HttpContext, TemplateService, Task<IResult>>)ReactivateAsync)
            .RequirePermission("Templates.Templates.Deactivate")
            .EolentOperation(Module, "templatesTemplatesReactivate", Tenancy.TenantScoped, "Template", "Reactivate a template.")
            .RequiresIfMatch()
            .EmitsETag()
            .Produces<TemplateResponse>(StatusCodes.Status200OK);
        return endpoints;
    }

    private static TemplateResponse Show(Template t) => new(t.Id, t.Name, t.Description, t.Status, t.HostNameList(), t.Version, t.CreatedAt, t.UpdatedAt);

    private static async Task<IResult> CreateAsync(HttpContext context, TemplateService service)
    {
        var request = await context.Request.ReadFromJsonAsync<CreateTemplate>(context.RequestAborted).ConfigureAwait(false)
            ?? throw new EolentValidationException([new ValidationItem("Eolent.Validation.Malformed")]);
        var template = await service.CreateAsync(request, context.RequestAborted).ConfigureAwait(false);
        context.Response.SetETag(template);
        return Results.Created($"/api/v1/templates/{template.Id}", Show(template));
    }

    private static async Task<IResult> GetAsync(string templateId, HttpContext context, TemplateService service)
    {
        var template = await service.GetRequiredAsync(EndpointSupport.ParseId(templateId), context.RequestAborted).ConfigureAwait(false);
        context.Response.SetETag(template);
        return Results.Ok(Show(template));
    }

    private static async Task<IResult> UpdateAsync(string templateId, HttpContext context, TemplateService service)
    {
        var template = await service.GetRequiredAsync(EndpointSupport.ParseId(templateId), context.RequestAborted).ConfigureAwait(false);

        // The precondition comes before the body is looked at (PRD X1): a stale or missing If-Match is 412 or 428 whatever the body says.
        context.Request.CheckIfMatch(template);
        var patch = await EndpointSupport.ReadPatchAsync(context).ConfigureAwait(false);
        var cleared = new HashSet<string>();
        var change = new UpdateTemplate
        {
            Name = EndpointSupport.ReadText(patch, "name", cleared),
            Description = EndpointSupport.ReadText(patch, "description", cleared),
            HostNames = EndpointSupport.ReadTextList(patch, "hostNames", cleared),
            Cleared = cleared,
        };
        await service.UpdateAsync(template, change, context.RequestAborted).ConfigureAwait(false);
        context.Response.SetETag(template);
        return Results.Ok(Show(template));
    }

    private static async Task<IResult> DeactivateAsync(string templateId, HttpContext context, TemplateService service)
    {
        var template = await service.GetRequiredAsync(EndpointSupport.ParseId(templateId), context.RequestAborted).ConfigureAwait(false);
        context.Request.CheckIfMatch(template);
        await service.DeactivateAsync(template, context.RequestAborted).ConfigureAwait(false);
        context.Response.SetETag(template);
        return Results.Ok(Show(template));
    }

    private static async Task<IResult> ReactivateAsync(string templateId, HttpContext context, TemplateService service)
    {
        var template = await service.GetRequiredAsync(EndpointSupport.ParseId(templateId), context.RequestAborted).ConfigureAwait(false);
        context.Request.CheckIfMatch(template);
        await service.ReactivateAsync(template, context.RequestAborted).ConfigureAwait(false);
        context.Response.SetETag(template);
        return Results.Ok(Show(template));
    }

    private static async Task<IResult> ListAsync(HttpContext context, TemplateService service, ListCursorCodec codec)
    {
        var request = ListQueryParser.Parse(context.Request, Spec);
        EndpointSupport.RequireSort(request, "createdAt");
        if (request.Search is { } text)
        {
            // A search is one page of the first matches by name: no filter, cursor, total or sort goes with it, and asking for one is refused, not ignored.
            if (request.Equal.Count > 0)
            {
                throw new EolentValidationException([ValidationItem.InvalidParameter("filter[" + request.Equal.Keys.First() + "]")]);
            }

            if (request.Cursor is not null)
            {
                throw new EolentValidationException([ValidationItem.InvalidParameter("cursor")]);
            }

            if (request.IncludeTotal)
            {
                throw new EolentValidationException([ValidationItem.InvalidParameter("includeTotal")]);
            }

            if (context.Request.Query.ContainsKey("sort"))
            {
                throw new EolentValidationException([ValidationItem.InvalidParameter("sort")]);
            }

            var found = await service.FindAsync(text, request.Limit, context.RequestAborted).ConfigureAwait(false);
            return Results.Json(new TemplateListResponse([.. found.Select(Show)], null, null));
        }

        var after = EndpointSupport.DecodePosition(codec, CursorPurpose, request);
        int? total = request.IncludeTotal ? await service.CountAsync(context.RequestAborted).ConfigureAwait(false) : null;
        var page = await service.ListAsync(request.Limit, after, context.RequestAborted).ConfigureAwait(false);
        var next = page.HasMore ? EndpointSupport.EncodePosition(codec, CursorPurpose, request, page.Items[^1].CreatedAt, page.Items[^1].Id) : null;
        return Results.Json(new TemplateListResponse([.. page.Items.Select(Show)], next, total));
    }
}
