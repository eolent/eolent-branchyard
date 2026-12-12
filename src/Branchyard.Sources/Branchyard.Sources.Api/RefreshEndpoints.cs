using System;
using System.Threading.Tasks;
using Branchyard.Sources.Application;
using Eolent.Kernel.AspNetCore;
using Eolent.Kernel.Errors;
using Eolent.Kernel.Manifests;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;

namespace Branchyard.Sources.Api;

/// <summary>What a refresh did: the poll of one source or project, now (PRD R7).</summary>
public sealed record RefreshResponse(int ProjectsPolled, int ProjectsFailed, int ProjectsSkipped, int ProjectsLeft, string? Failure, int Created, int Updated, int Closed);

/// <summary>The refresh of a project or a source: the poll that the schedule runs, started by a person (PRD R7).</summary>
public static class RefreshEndpoints
{
    private const string Module = SourcesEndpoints.Module;

    /// <summary>Maps the two refresh operations.</summary>
    public static IEndpointRouteBuilder MapRefreshOperations(this IEndpointRouteBuilder endpoints)
    {
        ArgumentNullException.ThrowIfNull(endpoints);
        endpoints.MapPost("/api/v1/projects/{projectId}/refresh", (Func<string, HttpContext, ProjectService, PollService, Task<IResult>>)RefreshProjectAsync)
            .RequirePermission("Sources.PullRequests.Refresh")
            .EolentOperation(Module, "sourcesProjectsRefresh", Tenancy.TenantScoped, "Project", "Poll a followed project now. It counts as a poll of its code host: refused with 429 when the host was polled less than ten seconds ago.")
            .Produces<RefreshResponse>(StatusCodes.Status200OK);
        endpoints.MapPost("/api/v1/sources/{sourceId}/refresh", (Func<string, HttpContext, SourceService, PollService, Task<IResult>>)RefreshSourceAsync)
            .RequirePermission("Sources.PullRequests.Refresh")
            .EolentOperation(Module, "sourcesSourcesRefresh", Tenancy.TenantScoped, "Source", "Poll every followed project of a code host now; refused with 429 when it was polled less than ten seconds ago.")
            .Produces<RefreshResponse>(StatusCodes.Status200OK);
        return endpoints;
    }

    private static async Task<IResult> RefreshProjectAsync(string projectId, HttpContext context, ProjectService projects, PollService poll)
    {
        var project = await projects.GetRequiredAsync(EndpointSupport.ParseId(projectId), context.RequestAborted).ConfigureAwait(false);
        if (!project.IsActive || !project.IsFollowed)
        {
            throw EolentException.Of("Sources.Project.NotFollowed", 409);
        }

        return Show(await poll.PollSourceAsync(project.SourceId, throttle: true, project.Id, context.RequestAborted).ConfigureAwait(false));
    }

    private static async Task<IResult> RefreshSourceAsync(string sourceId, HttpContext context, SourceService sources, PollService poll)
    {
        // An id of another tenant or of nothing is a 404 before anything is polled.
        var source = await sources.GetRequiredAsync(EndpointSupport.ParseId(sourceId), context.RequestAborted).ConfigureAwait(false);
        return Show(await poll.PollSourceAsync(source.Id, throttle: true, onlyProject: null, context.RequestAborted).ConfigureAwait(false));
    }

    private static IResult Show(SourcePollResult? result)
        => result is null
            ? throw EolentException.Of("Sources.Source.NotPollable", 409)
            : Results.Ok(new RefreshResponse(result.ProjectsPolled, result.ProjectsFailed, result.ProjectsSkipped, result.ProjectsLeft, result.Failure, result.Created, result.Updated, result.Closed));
}
