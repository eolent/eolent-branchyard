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

/// <summary>A project (a repository on a source) as the API shows it.</summary>
public sealed record ProjectResponse(Guid Id, Guid SourceId, string HostKey, string RepoKey, string Name, string? DefaultBranch, string CloneUrl, string? WebUrl, bool IsFollowed, string Status, DateTimeOffset? LastPolledAt, string LastPollStatus, string? LastPollError, string Version, DateTimeOffset CreatedAt, DateTimeOffset UpdatedAt);

/// <summary>The envelope of a list.</summary>
public sealed record ProjectListResponse(IReadOnlyList<ProjectResponse> Items, string? NextCursor, [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] int? TotalCount = null);

/// <summary>The operations of projects (PRD P1 to P4).</summary>
public static class ProjectEndpoints
{
    private const string Module = SourcesEndpoints.Module;
    private const string CursorPurpose = "sources-projects";

    private static readonly ListQuerySpec Spec = new()
    {
        Filterable = [new ListFilterSpec("sourceId", ListFilterType.Uuid), new ListFilterSpec("isFollowed")],
        Sortable = ["createdAt"],
        DefaultSort = new ListSort("createdAt", Descending: true),
    };

    /// <summary>Maps the operations of the project.</summary>
    public static IEndpointRouteBuilder MapProjectOperations(this IEndpointRouteBuilder endpoints)
    {
        ArgumentNullException.ThrowIfNull(endpoints);
        endpoints.MapGet("/api/v1/projects", (Func<HttpContext, ProjectService, ListCursorCodec, Task<IResult>>)ListAsync)
            .RequirePermission("Sources.Projects.Read")
            .EolentOperation(Module, "sourcesProjectsList", Tenancy.TenantScoped, "Project", "The repositories that are projects, newest first; filter by sourceId and isFollowed.")
            .EolentList(Spec)
            .Produces<ProjectListResponse>(StatusCodes.Status200OK);
        endpoints.MapPost("/api/v1/projects", (Func<HttpContext, ProjectService, Task<IResult>>)CreateAsync)
            .RequirePermission("Sources.Projects.Create")
            .EolentOperation(Module, "sourcesProjectsCreate", Tenancy.TenantScoped, "Project", "Add a repository as a project.")
            .Idempotent()
            .Accepts<CreateProject>("application/json")
            .EmitsETag()
            .Produces<ProjectResponse>(StatusCodes.Status201Created);
        endpoints.MapGet("/api/v1/projects/{projectId}", (Func<string, HttpContext, ProjectService, Task<IResult>>)GetAsync)
            .RequirePermission("Sources.Projects.Read")
            .EolentOperation(Module, "sourcesProjectsGet", Tenancy.TenantScoped, "Project", "One project.")
            .EmitsETag()
            .Produces<ProjectResponse>(StatusCodes.Status200OK);
        endpoints.MapPatch("/api/v1/projects/{projectId}", (Func<string, HttpContext, ProjectService, Task<IResult>>)UpdateAsync)
            .RequirePermission("Sources.Projects.Update")
            .EolentOperation(Module, "sourcesProjectsUpdate", Tenancy.TenantScoped, "Project", "Rename a project, follow it or stop following it (JSON Merge Patch).")
            .Accepts<UpdateProject>("application/merge-patch+json", "application/json")
            .RequiresIfMatch()
            .EmitsETag()
            .Produces<ProjectResponse>(StatusCodes.Status200OK);
        endpoints.MapPost("/api/v1/projects/{projectId}/deactivate", (Func<string, HttpContext, ProjectService, Task<IResult>>)DeactivateAsync)
            .RequirePermission("Sources.Projects.Deactivate")
            .EolentOperation(Module, "sourcesProjectsDeactivate", Tenancy.TenantScoped, "Project", "Deactivate a project; it is no longer followed.")
            .RequiresIfMatch()
            .EmitsETag()
            .Produces<ProjectResponse>(StatusCodes.Status200OK);
        endpoints.MapPost("/api/v1/projects/{projectId}/reactivate", (Func<string, HttpContext, ProjectService, Task<IResult>>)ReactivateAsync)
            .RequirePermission("Sources.Projects.Deactivate")
            .EolentOperation(Module, "sourcesProjectsReactivate", Tenancy.TenantScoped, "Project", "Reactivate a project; it is not followed until asked.")
            .RequiresIfMatch()
            .EmitsETag()
            .Produces<ProjectResponse>(StatusCodes.Status200OK);
        return endpoints;
    }

    private static ProjectResponse Show(Project p) => new(p.Id, p.SourceId, p.HostKey, p.RepoKey, p.Name, p.DefaultBranch, p.CloneUrl, p.WebUrl, p.IsFollowed, p.Status, p.LastPolledAt, p.LastPollStatus, p.LastPollError, p.Version, p.CreatedAt, p.UpdatedAt);

    private static async Task<IResult> CreateAsync(HttpContext context, ProjectService service)
    {
        var request = await context.Request.ReadFromJsonAsync<CreateProject>(context.RequestAborted).ConfigureAwait(false)
            ?? throw new EolentValidationException([new ValidationItem("Eolent.Validation.Malformed")]);
        var project = await service.CreateAsync(request, context.RequestAborted).ConfigureAwait(false);
        context.Response.SetETag(project);
        return Results.Created($"/api/v1/projects/{project.Id}", Show(project));
    }

    private static async Task<IResult> GetAsync(string projectId, HttpContext context, ProjectService service)
    {
        var project = await service.GetRequiredAsync(EndpointSupport.ParseId(projectId), context.RequestAborted).ConfigureAwait(false);
        context.Response.SetETag(project);
        return Results.Ok(Show(project));
    }

    private static async Task<IResult> UpdateAsync(string projectId, HttpContext context, ProjectService service)
    {
        var project = await service.GetRequiredAsync(EndpointSupport.ParseId(projectId), context.RequestAborted).ConfigureAwait(false);
        context.Request.CheckIfMatch(project);
        var patch = await EndpointSupport.ReadPatchAsync(context).ConfigureAwait(false);
        var cleared = new HashSet<string>();
        var change = new UpdateProject
        {
            Name = EndpointSupport.ReadText(patch, "name", cleared),
            IsFollowed = EndpointSupport.ReadBool(patch, "isFollowed", cleared),
            Cleared = cleared,
        };
        await service.UpdateAsync(project, change, context.RequestAborted).ConfigureAwait(false);
        context.Response.SetETag(project);
        return Results.Ok(Show(project));
    }

    private static async Task<IResult> DeactivateAsync(string projectId, HttpContext context, ProjectService service)
    {
        var project = await service.GetRequiredAsync(EndpointSupport.ParseId(projectId), context.RequestAborted).ConfigureAwait(false);
        context.Request.CheckIfMatch(project);
        await service.DeactivateAsync(project, context.RequestAborted).ConfigureAwait(false);
        context.Response.SetETag(project);
        return Results.Ok(Show(project));
    }

    private static async Task<IResult> ReactivateAsync(string projectId, HttpContext context, ProjectService service)
    {
        var project = await service.GetRequiredAsync(EndpointSupport.ParseId(projectId), context.RequestAborted).ConfigureAwait(false);
        context.Request.CheckIfMatch(project);
        await service.ReactivateAsync(project, context.RequestAborted).ConfigureAwait(false);
        context.Response.SetETag(project);
        return Results.Ok(Show(project));
    }

    private static async Task<IResult> ListAsync(HttpContext context, ProjectService service, ListCursorCodec codec)
    {
        var request = ListQueryParser.Parse(context.Request, Spec);
        EndpointSupport.RequireSort(request, "createdAt");
        var filter = new ProjectFilter(SingleGuid(request, "sourceId"), SingleBool(request, "isFollowed"));
        var after = EndpointSupport.DecodePosition(codec, CursorPurpose, request);
        int? total = request.IncludeTotal ? await service.CountAsync(filter, context.RequestAborted).ConfigureAwait(false) : null;
        var page = await service.ListAsync(request.Limit, after, filter, context.RequestAborted).ConfigureAwait(false);
        var next = page.HasMore ? EndpointSupport.EncodePosition(codec, CursorPurpose, request, page.Items[^1].CreatedAt, page.Items[^1].Id) : null;
        return Results.Json(new ProjectListResponse([.. page.Items.Select(Show)], next, total));
    }

    private static Guid? SingleGuid(ListRequest request, string name)
        => request.Equal.TryGetValue(name, out var values) && values.Count == 1 && values[0] is Guid id ? id : null;

    private static bool? SingleBool(ListRequest request, string name)
    {
        if (!request.Equal.TryGetValue(name, out var values) || values.Count != 1)
        {
            return null;
        }

        return values[0] switch
        {
            string s when string.Equals(s, "true", StringComparison.OrdinalIgnoreCase) => true,
            string s when string.Equals(s, "false", StringComparison.OrdinalIgnoreCase) => false,
            _ => throw new EolentValidationException([ValidationItem.InvalidParameter("filter[" + name + "]")]),
        };
    }
}
