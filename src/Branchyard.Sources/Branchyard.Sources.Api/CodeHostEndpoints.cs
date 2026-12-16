using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using Branchyard.Sources.Application;
using Eolent.Kernel.AspNetCore;
using Eolent.Kernel.Errors;
using Eolent.Kernel.Manifests;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;

namespace Branchyard.Sources.Api;

/// <summary>The answer of a connection test (PRD S3): a stable error code or the host's version, never the credential.</summary>
public sealed record ConnectionTestResponse(bool Success, string? ServerVersion, string? ErrorCode);

/// <summary>A repository a host offers (PRD P1); not stored until it is added as a project.</summary>
public sealed record HostRepositoryResponse(string HostKey, string RepoKey, string Name, string? DefaultBranch, string? CloneUrl, string? WebUrl);

/// <summary>A page of repositories. <c>nextStart</c> is where to ask for the next page, or null after the last (the host pages by offset, not by cursor).</summary>
public sealed record HostRepositoryPageResponse(IReadOnlyList<HostRepositoryResponse> Items, int? NextStart);

/// <summary>The operations that call the code host on behalf of a person.</summary>
public static class CodeHostEndpoints
{
    private const string Module = SourcesEndpoints.Module;

    /// <summary>Maps the connection test and the discovery of repositories.</summary>
    public static IEndpointRouteBuilder MapCodeHostOperations(this IEndpointRouteBuilder endpoints)
    {
        ArgumentNullException.ThrowIfNull(endpoints);
        endpoints.MapPost("/api/v1/sources/{sourceId}/test-connection", (Func<string, HttpContext, CodeHostService, Task<IResult>>)TestAsync)
            .RequirePermission("Sources.CodeHosts.TestConnection")
            .EolentOperation(Module, "sourcesSourcesTestConnection", Tenancy.TenantScoped, "Source", "Test the connection to a code host: it answers success with the host's version, or a stable error code.")
            .Produces<ConnectionTestResponse>(StatusCodes.Status200OK);
        endpoints.MapGet("/api/v1/sources/{sourceId}/repositories", (Func<string, HttpContext, CodeHostService, Task<IResult>>)RepositoriesAsync)
            .RequirePermission("Sources.Projects.Discover")
            .EolentOperation(Module, "sourcesSourcesRepositories", Tenancy.TenantScoped, "Source", "The repositories a code host offers, one page from the offset 'start', of one host key when 'hostKey' is given. Nothing is stored.")
            .WithQueryParameter("start", "integer", "The offset of the page to read; 0 when absent.")
            .WithQueryParameter("hostKey", "string", "Only the repositories of this host key (a project key or a user).")
            .Produces<HostRepositoryPageResponse>(StatusCodes.Status200OK);
        return endpoints;
    }

    private static async Task<IResult> TestAsync(string sourceId, HttpContext context, CodeHostService service)
    {
        var result = await service.TestConnectionAsync(EndpointSupport.ParseId(sourceId), context.RequestAborted).ConfigureAwait(false);
        return Results.Ok(new ConnectionTestResponse(result.Success, result.ServerVersion, result.ErrorCode));
    }

    private static async Task<IResult> RepositoriesAsync(string sourceId, HttpContext context, CodeHostService service)
    {
        var start = 0;
        if (context.Request.Query.TryGetValue("start", out var text) && !int.TryParse(text.ToString(), System.Globalization.NumberStyles.None, System.Globalization.CultureInfo.InvariantCulture, out start))
        {
            throw new EolentValidationException([ValidationItem.InvalidParameter("start")]);
        }

        var page = await service.ListRepositoriesAsync(EndpointSupport.ParseId(sourceId), context.Request.Query["hostKey"].ToString(), start, context.RequestAborted).ConfigureAwait(false);
        return Results.Ok(new HostRepositoryPageResponse([.. page.Items.Select(static r => new HostRepositoryResponse(r.HostKey, r.RepoKey, r.Name, r.DefaultBranch, r.CloneUrl, r.WebUrl))], page.NextStart));
    }
}
