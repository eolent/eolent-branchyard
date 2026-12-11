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

/// <summary>A pull request as the API shows it. Only metadata (PRD R8); the author's name is personal data.</summary>
public sealed record PullRequestResponse(Guid Id, Guid ProjectId, int Number, string Title, string? AuthorName, string SourceBranch, string TargetBranch, string HeadCommit, bool IsFromFork, string State, string? WebUrl, DateTimeOffset? OpenedAt, DateTimeOffset? UpdatedAtHost, DateTimeOffset? ClosedAt, DateTimeOffset FirstSeenAt, DateTimeOffset LastSeenAt, string Version);

/// <summary>The envelope of a list.</summary>
public sealed record PullRequestListResponse(IReadOnlyList<PullRequestResponse> Items, string? NextCursor, [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] int? TotalCount = null);

/// <summary>The reads of pull requests (PRD R6). They are written by the poll only, so there is no operation that changes one.</summary>
public static class PullRequestEndpoints
{
    private const string Module = SourcesEndpoints.Module;
    private const string CursorPurpose = "sources-pull-requests";

    private static readonly ListQuerySpec Spec = new()
    {
        Filterable = [new ListFilterSpec("projectId", ListFilterType.Uuid), new ListFilterSpec("state")],
        Sortable = ["updatedAtHost"],
        DefaultSort = new ListSort("updatedAtHost", Descending: true),
        Searchable = true,
    };

    /// <summary>Maps the operations of the pull request.</summary>
    public static IEndpointRouteBuilder MapPullRequestOperations(this IEndpointRouteBuilder endpoints)
    {
        ArgumentNullException.ThrowIfNull(endpoints);
        endpoints.MapGet("/api/v1/pull-requests", (Func<HttpContext, PullRequestService, ListCursorCodec, Task<IResult>>)ListAsync)
            .RequirePermission("Sources.PullRequests.Read")
            .EolentOperation(Module, "sourcesPullRequestsList", Tenancy.TenantScoped, "PullRequest", "Pull requests, newest host update first. Open ones unless filter[state] names a state; a blank filter[state] lists every state. q matches the title, the branch names and the author.")
            .EolentList(Spec)
            .Produces<PullRequestListResponse>(StatusCodes.Status200OK);
        endpoints.MapGet("/api/v1/pull-requests/{pullRequestId}", (Func<string, HttpContext, PullRequestService, Task<IResult>>)GetAsync)
            .RequirePermission("Sources.PullRequests.Read")
            .EolentOperation(Module, "sourcesPullRequestsGet", Tenancy.TenantScoped, "PullRequest", "One pull request.")
            .EmitsETag()
            .Produces<PullRequestResponse>(StatusCodes.Status200OK);
        return endpoints;
    }

    private static PullRequestResponse Show(PullRequest p) => new(p.Id, p.ProjectId, p.Number, p.Title, p.AuthorName, p.SourceBranch, p.TargetBranch, p.HeadCommit, p.IsFromFork, p.State, p.WebUrl, p.OpenedAt, p.UpdatedAtHost, p.ClosedAt, p.FirstSeenAt, p.LastSeenAt, p.Version);

    private static async Task<IResult> GetAsync(string pullRequestId, HttpContext context, PullRequestService service)
    {
        var pullRequest = await service.GetRequiredAsync(EndpointSupport.ParseId(pullRequestId), context.RequestAborted).ConfigureAwait(false);
        context.Response.SetETag(pullRequest);
        return Results.Ok(Show(pullRequest));
    }

    private static async Task<IResult> ListAsync(HttpContext context, PullRequestService service, ListCursorCodec codec)
    {
        var request = ListQueryParser.Parse(context.Request, Spec);
        EndpointSupport.RequireSort(request, "updatedAtHost");
        Guid? projectId = request.Equal.TryGetValue("projectId", out var ids) && ids.Count == 1 && ids[0] is Guid id ? id : null;

        // PRD R6: open by default; a state that is named filters by it; a blank state filters nothing.
        string? state = request.Equal.TryGetValue("state", out var states) && states.Count == 1 ? states[0] as string : null;
        if (state is null && context.Request.Query.ContainsKey("filter[state]"))
        {
            state = PullRequestService.AllStates;
        }

        if (state is { Length: > 0 } && !PullRequestState.IsKnown(state))
        {
            throw new EolentValidationException([ValidationItem.InvalidParameter("filter[state]")]);
        }

        var filter = new PullRequestFilter(projectId, state, request.Search);
        var after = EndpointSupport.DecodePosition(codec, CursorPurpose, request);
        int? total = request.IncludeTotal ? await service.CountAsync(filter, context.RequestAborted).ConfigureAwait(false) : null;
        var page = await service.ListAsync(request.Limit, after, filter, context.RequestAborted).ConfigureAwait(false);
        string? next = null;
        if (page.HasMore)
        {
            var last = page.Items[^1];
            next = EndpointSupport.EncodePosition(codec, CursorPurpose, request, last.UpdatedAtHost ?? last.FirstSeenAt, last.Id);
        }

        return Results.Json(new PullRequestListResponse([.. page.Items.Select(Show)], next, total));
    }
}
