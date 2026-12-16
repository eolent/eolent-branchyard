using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text.Json.Serialization;
using System.Threading.Tasks;
using Branchyard.Environments.Application;
using Branchyard.Environments.Domain;
using Eolent.Kernel.AspNetCore;
using Eolent.Kernel.Errors;
using Eolent.Kernel.Manifests;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using Environment = Branchyard.Environments.Domain.Environment;

namespace Branchyard.Environments.Api;

/// <summary>An exposed component's address (PRD E7).</summary>
/// <param name="Component">The component.</param>
/// <param name="Url">Its address.</param>
public sealed record LinkResponse(string Component, string Url);

/// <summary>What one deployment used for one built component.</summary>
public sealed record SlotResponse(string Component, string RefKind, string ProjectKey, string Branch, string Commit, Guid? PullRequestId, int? PullRequestNumber, string? PullRequestTitle, bool Pinned, Guid ProjectId);

/// <summary>A deployment as the API shows it (PRD D2): the rendering is never shown here.</summary>
public sealed record DeploymentResponse(
    Guid Id,
    int Sequence,
    string Reason,
    string State,
    string? WaitingFor,
    DateTimeOffset RequestedAt,
    DateTimeOffset? StartedAt,
    DateTimeOffset? FinishedAt,
    string? FailureCode,
    string? FailureSummary,
    IReadOnlyList<SlotResponse> Slots);

/// <summary>A stack or clone the engine has and no environment owns (PRD M1). A type of its own: the same type twice in one description makes a reference the web's generator cannot resolve.</summary>
public sealed record EngineOnlyItemResponse(string Kind, string Name);

/// <summary>A stack or clone a deployed environment owns and the engine lacks (PRD M1).</summary>
public sealed record RecordsOnlyItemResponse(string Kind, string Name, Guid EnvironmentId);

/// <summary>The answer of the test of the engine connection (PRD M4): success with the number of disks the engine's server reported, or a stable error code.</summary>
public sealed record EngineTestResponse(bool Success, string? ErrorCode, int Disks);

/// <summary>The last comparison of the engine with the records (PRD M1); <c>RanAt</c> is null before the first run.</summary>
public sealed record EngineReportResponse(
    DateTimeOffset? RanAt,
    string? EngineError,
    IReadOnlyList<EngineOnlyItemResponse> OnlyInEngine,
    IReadOnlyList<RecordsOnlyItemResponse> OnlyInRecords,
    DateTimeOffset? PrunedAt,
    string? PruneError,
    EngineDiskResponse? Disk,
    string? DiskError);

/// <summary>The use of the engine server's data disk (PRD M2); <c>Warning</c> is true when it is over 80 % full.</summary>
public sealed record EngineDiskResponse(string Mount, double UsedGb, double TotalGb, double Percent, bool Warning);

/// <summary>The log tail of a deployment (PRD D2): the end of the engine's log, secrets replaced by their names; null once the maintenance job cleared it.</summary>
public sealed record DeploymentLogResponse(string? LogTail, DateTimeOffset? LogTailClearedAt);

/// <summary>The preview of an environment (PRD D9). Its secrets are placeholders.</summary>
public sealed record PreviewResponse(string Compose, string Digest, IReadOnlyList<SlotResponse> Slots);

/// <summary>An environment as the API shows it. One that is kept (PRD E9) has no <c>expiresAt</c> and no <c>workdaysLeft</c>. <c>version</c> is the concurrency token. Its secrets are never shown (PRD D5).</summary>
public sealed record EnvironmentResponse(
    Guid Id,
    string Name,
    string HostName,
    Guid TemplateId,
    string TemplateName,
    Guid TemplateVersionId,
    int TemplateVersionNumber,
    string OwnerSubject,
    string WantedState,
    string ObservedState,
    DateTimeOffset? ObservedAt,
    string? ObservationNote,
    string? FollowNotice,
    DateTimeOffset? ExpiresAt,
    int? WorkdaysLeft,
    DateTimeOffset? KeptAt,
    string? KeptBy,
    string? KeptReason,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] int? QueuePosition,
    DateTimeOffset? StoppedAt,
    DateTimeOffset? DestroyAt,
    DateTimeOffset? DestroyedAt,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] DeploymentResponse? LastDeployment,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] IReadOnlyList<LinkResponse>? Links,
    string Version,
    DateTimeOffset CreatedAt,
    DateTimeOffset UpdatedAt);

/// <summary>The envelope of a list (spec/api-conventions.md section 5).</summary>
public sealed record EnvironmentListResponse(IReadOnlyList<EnvironmentResponse> Items, string? NextCursor, [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] int? TotalCount = null);

/// <summary>The deployments of an environment, newest first.</summary>
public sealed record DeploymentListResponse(IReadOnlyList<DeploymentResponse> Items);

/// <summary>The template versions a new environment can be made from.</summary>
public sealed record DeployOptionListResponse(IReadOnlyList<DeployOption> Items);

/// <summary>The operations of the environments, each declared once with <c>EolentOperation</c>.</summary>
public static class EnvironmentEndpoints
{
    private const string Module = EnvironmentsEndpoints.Module;
    private const string CursorPurpose = "environments-environments";

    private static readonly ListQuerySpec Spec = new()
    {
        Sortable = ["createdAt"],
        DefaultSort = new ListSort("createdAt", Descending: true),
    };

    /// <summary>Maps the operations of the environments.</summary>
    public static IEndpointRouteBuilder MapEnvironmentOperations(this IEndpointRouteBuilder endpoints)
    {
        ArgumentNullException.ThrowIfNull(endpoints);
        endpoints.MapGet("/api/v1/environments", (Func<HttpContext, EnvironmentService, ListCursorCodec, Task<IResult>>)ListAsync)
            .RequirePermission("Environments.Environments.Read")
            .EolentOperation(Module, "environmentsEnvironmentsList", Tenancy.TenantScoped, "Environment", "The environments, destroyed ones included, newest first.")
            .EolentList(Spec)
            .Produces<EnvironmentListResponse>(StatusCodes.Status200OK);
        endpoints.MapPost("/api/v1/environments", (Func<HttpContext, EnvironmentService, Task<IResult>>)CreateAsync)
            .RequirePermission("Environments.Environments.Create")
            .EolentOperation(Module, "environmentsEnvironmentsCreate", Tenancy.TenantScoped, "Environment", "Create an environment from a published template version, with a ref per built component, and queue its first deployment. Refused when the limit of environments is reached or no host name is free (409), or a ref cannot be resolved (422).")
            .Idempotent()
            .Accepts<CreateEnvironment>("application/json")
            .EmitsETag()
            .ProducesProblem(StatusCodes.Status409Conflict)
            .ProducesProblem(StatusCodes.Status422UnprocessableEntity)
            .ProducesProblem(StatusCodes.Status502BadGateway)
            .Produces<EnvironmentResponse>(StatusCodes.Status201Created);
        endpoints.MapGet("/api/v1/environments/{environmentId}", (Func<string, HttpContext, EnvironmentService, Task<IResult>>)GetAsync)
            .RequirePermission("Environments.Environments.Read")
            .EolentOperation(Module, "environmentsEnvironmentsGet", Tenancy.TenantScoped, "Environment", "One environment with its last deployment and its links.")
            .EmitsETag()
            .Produces<EnvironmentResponse>(StatusCodes.Status200OK);
        endpoints.MapGet("/api/v1/environment-engine-report", (Func<HttpContext, EnvironmentService, Task<IResult>>)EngineReportAsync)
            .RequirePermission("Environments.EngineReport.Read")
            .EolentOperation(Module, "environmentsEngineReportGet", Tenancy.TenantScoped, "EngineReport", "What the engine has under Branchyard's names and Branchyard has no record of, and what Branchyard records and the engine lacks, as the daily maintenance job last found it. It only reports; nothing is deleted. ranAt is null before the first comparison; engineError says why the engine could not be read; prunedAt and pruneError tell how the last cleaning of unused images and build cache went; disk shows the use of the data disk with a warning over 80 %.")
            .Produces<EngineReportResponse>(StatusCodes.Status200OK);
        endpoints.MapPost("/api/v1/environment-engine/test-connection", (Func<HttpContext, EnvironmentMaintenance, Task<IResult>>)TestEngineAsync)
            .RequirePermission("Environments.EngineReport.Test")
            .EolentOperation(Module, "environmentsEngineTestConnection", Tenancy.TenantScoped, "EngineReport", "Test the connection to the container engine with one read-only question: it answers success with the number of disks the engine's server reported, or a stable error code (not configured, unreachable, unauthorised, refused, an answer it does not understand). Nothing is changed or stored.")
            .Produces<EngineTestResponse>(StatusCodes.Status200OK);
        endpoints.MapGet("/api/v1/environments/{environmentId}/deployments/{deploymentId}/log", (Func<string, string, HttpContext, EnvironmentService, Task<IResult>>)DeploymentLogAsync)
            .RequirePermission("Environments.Environments.Read")
            .EolentOperation(Module, "environmentsDeploymentsLog", Tenancy.TenantScoped, "Deployment", "The end of the engine's log of one deployment, with every secret replaced by its name. It is kept for the days of the setting Environments.LogRetentionDays after the deployment finished and then cleared (logTail is null); it stays after the environment is destroyed. Not found when the deployment is not one of the environment.")
            .Produces<DeploymentLogResponse>(StatusCodes.Status200OK);
        endpoints.MapGet("/api/v1/environments/{environmentId}/preview", (Func<string, HttpContext, EnvironmentService, Task<IResult>>)PreviewAsync)
            .RequirePermission("Environments.Preview.Read")
            .EolentOperation(Module, "environmentsEnvironmentsPreview", Tenancy.TenantScoped, "Environment", "The rendering the environment would get if it were deployed now, with the refs resolved again and every secret as a placeholder. Changes nothing. Refused for a destroyed environment (409), when the rendering cannot be made or a ref cannot be resolved (422), or when the code host cannot tell the head of a branch (502).")
            .ProducesProblem(StatusCodes.Status409Conflict)
            .ProducesProblem(StatusCodes.Status422UnprocessableEntity)
            .ProducesProblem(StatusCodes.Status502BadGateway)
            .Produces<PreviewResponse>(StatusCodes.Status200OK);
        endpoints.MapGet("/api/v1/environments/{environmentId}/deployments", (Func<string, HttpContext, EnvironmentService, Task<IResult>>)DeploymentsAsync)
            .RequirePermission("Environments.Environments.Read")
            .EolentOperation(Module, "environmentsDeploymentsList", Tenancy.TenantScoped, "Deployment", "The deployments of an environment, newest first.")
            .Produces<DeploymentListResponse>(StatusCodes.Status200OK);
        endpoints.MapPost("/api/v1/environments/{environmentId}/preview", (Func<string, HttpContext, EnvironmentService, Task<IResult>>)PreviewWithAsync)
            .RequirePermission("Environments.Preview.Read")
            .EolentOperation(Module, "environmentsEnvironmentsPreviewWith", Tenancy.TenantScoped, "Environment", "The rendering the environment would get if it were redeployed with these refs (a branch, or a pull request that follows or is pinned; a component that is not listed keeps the ref of the last deployment, resolved again), with every secret as a placeholder. A POST because it takes a body; it changes nothing and stores nothing. Naming refs needs the right to change the environment, as a redeploy does (403 otherwise). Refused for a destroyed environment (409), when the rendering cannot be made or a ref cannot be resolved (422), or when the code host cannot tell the head of a branch (502).")
            .Accepts<RedeployEnvironment>("application/json")
            .ProducesProblem(StatusCodes.Status409Conflict)
            .ProducesProblem(StatusCodes.Status422UnprocessableEntity)
            .ProducesProblem(StatusCodes.Status502BadGateway)
            .Produces<PreviewResponse>(StatusCodes.Status200OK);
        endpoints.MapPost("/api/v1/environments/{environmentId}/redeploy", (Func<string, HttpContext, EnvironmentService, Task<IResult>>)RedeployAsync)
            .RequirePermission("Environments.Environments.ChangeOwn")
            .EolentOperation(Module, "environmentsEnvironmentsRedeploy", Tenancy.TenantScoped, "Environment", "Queue another deployment, with the refs of the last one resolved again or with other ones. Refused while one waits or after a destroy (409), or when a ref cannot be resolved (422).")
            .Accepts<RedeployEnvironment>("application/json")
            .RequiresIfMatch()
            .EmitsETag()
            .ProducesProblem(StatusCodes.Status409Conflict)
            .ProducesProblem(StatusCodes.Status422UnprocessableEntity)
            .ProducesProblem(StatusCodes.Status502BadGateway)
            .Produces<EnvironmentResponse>(StatusCodes.Status200OK);
        endpoints.MapPost("/api/v1/environments/{environmentId}/stop", (Func<string, HttpContext, EnvironmentService, Task<IResult>>)StopAsync)
            .RequirePermission("Environments.Environments.ChangeOwn")
            .EolentOperation(Module, "environmentsEnvironmentsStop", Tenancy.TenantScoped, "Environment", "Stop an environment: a waiting deployment is cancelled and the worker stops its containers; its data, database and host name stay. Stopping a stopped environment changes nothing. Refused for a destroyed one.")
            .RequiresIfMatch()
            .EmitsETag()
            .ProducesProblem(StatusCodes.Status409Conflict)
            .Produces<EnvironmentResponse>(StatusCodes.Status200OK);
        endpoints.MapPost("/api/v1/environments/{environmentId}/extend", (Func<string, HttpContext, EnvironmentService, Task<IResult>>)ExtendAsync)
            .RequirePermission("Environments.Environments.ChangeOwn")
            .EolentOperation(Module, "environmentsEnvironmentsExtend", Tenancy.TenantScoped, "Environment", "Add workdays to the expiry of a running environment (or to now, when it has passed). The total from now is never more than the longest life.")
            .Accepts<ExtendEnvironment>("application/json")
            .RequiresIfMatch()
            .EmitsETag()
            .ProducesProblem(StatusCodes.Status409Conflict)
            .ProducesProblem(StatusCodes.Status422UnprocessableEntity)
            .Produces<EnvironmentResponse>(StatusCodes.Status200OK);
        endpoints.MapPost("/api/v1/environments/{environmentId}/keep", (Func<string, HttpContext, EnvironmentService, Task<IResult>>)KeepAsync)
            .RequirePermission("Environments.Environments.Keep")
            .EolentOperation(Module, "environmentsEnvironmentsKeep", Tenancy.TenantScoped, "Environment", "Keep an environment running without an expiry: it is neither stopped for its age nor destroyed after a stop, until it is released. Needs a reason; keeping it again replaces the reason and who keeps it, not since when. It still takes its place of the running limit, and can be stopped or destroyed by hand. Refused for a destroyed one (409).")
            .Accepts<KeepEnvironment>("application/json")
            .RequiresIfMatch()
            .EmitsETag()
            .ProducesProblem(StatusCodes.Status409Conflict)
            .Produces<EnvironmentResponse>(StatusCodes.Status200OK);
        endpoints.MapPost("/api/v1/environments/{environmentId}/release", (Func<string, HttpContext, EnvironmentService, Task<IResult>>)ReleaseAsync)
            .RequirePermission("Environments.Environments.Keep")
            .EolentOperation(Module, "environmentsEnvironmentsRelease", Tenancy.TenantScoped, "Environment", "Stop keeping an environment: it expires again, with the default life from now; a stopped one is destroyed when the grace period from now has passed. Releasing one that is not kept changes nothing. Refused for a destroyed one (409).")
            .RequiresIfMatch()
            .EmitsETag()
            .ProducesProblem(StatusCodes.Status409Conflict)
            .Produces<EnvironmentResponse>(StatusCodes.Status200OK);
        endpoints.MapPost("/api/v1/environments/{environmentId}/start", (Func<string, HttpContext, EnvironmentService, Task<IResult>>)StartAsync)
            .RequirePermission("Environments.Environments.ChangeOwn")
            .EolentOperation(Module, "environmentsEnvironmentsStart", Tenancy.TenantScoped, "Environment", "Start a stopped environment: it is wanted running and a deployment brings it back, with the refs of the last one resolved again or with other ones. It waits in the queue for a place of the running limit (queuePosition) and is deployed when the worker grants one. Refused for an environment that is not stopped or was destroyed (409), or when a ref cannot be resolved (422).")
            .Accepts<StartEnvironment>("application/json")
            .RequiresIfMatch()
            .EmitsETag()
            .ProducesProblem(StatusCodes.Status409Conflict)
            .ProducesProblem(StatusCodes.Status422UnprocessableEntity)
            .ProducesProblem(StatusCodes.Status502BadGateway)
            .Produces<EnvironmentResponse>(StatusCodes.Status200OK);
        endpoints.MapPost("/api/v1/environments/{environmentId}/destroy", (Func<string, HttpContext, EnvironmentService, Task<IResult>>)DestroyAsync)
            .RequirePermission("Environments.Environments.ChangeOwn")
            .EolentOperation(Module, "environmentsEnvironmentsDestroy", Tenancy.TenantScoped, "Environment", "Destroy an environment: its containers, stack and clones are removed by the worker, then its name and host name are free. It cannot be undone.")
            .RequiresIfMatch()
            .EmitsETag()
            .Produces<EnvironmentResponse>(StatusCodes.Status200OK);
        endpoints.MapGet("/api/v1/environment-options", (Func<HttpContext, EnvironmentService, Task<IResult>>)OptionsAsync)
            .RequirePermission("Environments.Environments.Create")
            .EolentOperation(Module, "environmentsOptionsList", Tenancy.TenantScoped, "Environment", "The published template versions a new environment can be made from, with their components and free host names.")
            .Produces<DeployOptionListResponse>(StatusCodes.Status200OK);
        return endpoints;
    }

    private static EnvironmentResponse Show(Environment e, EnvironmentClock clock, Deployment? last = null, IReadOnlyList<(string Component, string Url)>? links = null) => new(
        e.Id, e.Name, e.HostName, e.TemplateId, e.TemplateName, e.TemplateVersionId, e.TemplateVersionNumber, e.OwnerSubject, e.WantedState, e.ObservedState, e.ObservedAt, e.ObservationNote, e.FollowNotice, e.IsKept ? null : e.ExpiresAt, e.IsKept ? null : e.WantedState == WantedStates.Running ? Workdays.Between(clock.Now, e.ExpiresAt) : 0, e.KeptAt, e.KeptBy, e.KeptReason, clock.Positions.TryGetValue(e.Id, out var position) ? position : null, e.StoppedAt, e.DestroyAtOf(clock.Grace), e.DestroyedAt,
        last is null ? null : Show(last), links?.Select(static l => new LinkResponse(l.Component, l.Url)).ToList(), e.Version, e.CreatedAt, e.UpdatedAt);

    private static DeploymentResponse Show(Deployment d) => new(
        d.Id, d.Sequence, d.Reason, d.State, d.WaitingFor, d.RequestedAt, d.StartedAt, d.FinishedAt, d.FailureCode, d.FailureSummary,
        [.. EnvironmentService.SlotsOf(d).Select(static s => new SlotResponse(s.Component, s.RefKind, s.ProjectKey, s.Branch, s.Commit, s.PullRequestId, s.PullRequestNumber, s.PullRequestTitle, s.Pinned, s.ProjectId))]);

    private static async Task<IResult> ListAsync(HttpContext context, EnvironmentService service, ListCursorCodec codec)
    {
        var request = ListQueryParser.Parse(context.Request, Spec);
        var sort = request.Sort[0];
        if (request.Sort.Count > 1 || sort.Property != "createdAt" || !sort.Descending)
        {
            throw new EolentValidationException([ValidationItem.InvalidParameter("sort")]);
        }

        if (request.IncludeTotal)
        {
            throw new EolentValidationException([ValidationItem.InvalidParameter("includeTotal")]);
        }

        EnvironmentPosition? after = null;
        if (request.Cursor is not null)
        {
            var position = codec.Decode(CursorPurpose, request, request.Cursor);
            if (position is null || position.Count != 2 || !Guid.TryParse(position[1], out var id)
                || !DateTimeOffset.TryParse(position[0], CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal | DateTimeStyles.AdjustToUniversal, out var created))
            {
                throw new EolentValidationException([ValidationItem.InvalidParameter("cursor")]);
            }

            after = new EnvironmentPosition(created, id);
        }

        var clock = await service.ClockAsync(context.RequestAborted).ConfigureAwait(false);
        var page = await service.ListAsync(request.Limit, after, includeDestroyed: true, context.RequestAborted).ConfigureAwait(false);
        string? next = null;
        if (page.HasMore)
        {
            var last = page.Items[^1];
            next = codec.Encode(CursorPurpose, request, [last.CreatedAt.UtcDateTime.ToString("O", CultureInfo.InvariantCulture), last.Id.ToString()]);
        }

        return Results.Json(new EnvironmentListResponse([.. page.Items.Select(e => Show(e, clock))], next));
    }

    private static async Task<IResult> CreateAsync(HttpContext context, EnvironmentService service)
    {
        var request = await context.Request.ReadFromJsonAsync<CreateEnvironment>(context.RequestAborted).ConfigureAwait(false)
            ?? throw new EolentValidationException([new ValidationItem("Eolent.Validation.Malformed")]);
        var (environment, deployment) = await service.CreateAsync(request, context.RequestAborted).ConfigureAwait(false);
        context.Response.SetETag(environment);
        return Results.Created($"/api/v1/environments/{environment.Id}", Show(environment, await service.ClockAsync(context.RequestAborted).ConfigureAwait(false), deployment, await service.LinksAsync(environment, context.RequestAborted).ConfigureAwait(false)));
    }

    private static async Task<IResult> GetAsync(string environmentId, HttpContext context, EnvironmentService service)
    {
        var environment = await service.GetRequiredAsync(ParseId(environmentId), context.RequestAborted).ConfigureAwait(false);
        var deployments = await service.DeploymentsAsync(environment.Id, context.RequestAborted).ConfigureAwait(false);
        context.Response.SetETag(environment);
        return Results.Ok(Show(environment, await service.ClockAsync(context.RequestAborted).ConfigureAwait(false), (deployments.Count > 0 ? deployments[0] : null), await service.LinksAsync(environment, context.RequestAborted).ConfigureAwait(false)));
    }

    private static async Task<IResult> DeploymentsAsync(string environmentId, HttpContext context, EnvironmentService service)
    {
        var environment = await service.GetRequiredAsync(ParseId(environmentId), context.RequestAborted).ConfigureAwait(false);
        var deployments = await service.DeploymentsAsync(environment.Id, context.RequestAborted).ConfigureAwait(false);
        return Results.Ok(new DeploymentListResponse([.. deployments.Select(Show)]));
    }

    private static async Task<IResult> RedeployAsync(string environmentId, HttpContext context, EnvironmentService service)
    {
        var environment = await service.GetRequiredAsync(ParseId(environmentId), context.RequestAborted).ConfigureAwait(false);
        context.Request.CheckIfMatch(environment);
        var request = await context.Request.ReadFromJsonAsync<RedeployEnvironment>(context.RequestAborted).ConfigureAwait(false) ?? new RedeployEnvironment(null);
        var deployment = await service.RedeployAsync(environment, request, context.RequestAborted).ConfigureAwait(false);
        context.Response.SetETag(environment);
        return Results.Ok(Show(environment, await service.ClockAsync(context.RequestAborted).ConfigureAwait(false), deployment, await service.LinksAsync(environment, context.RequestAborted).ConfigureAwait(false)));
    }

    private static async Task<IResult> StopAsync(string environmentId, HttpContext context, EnvironmentService service)
    {
        var environment = await service.GetRequiredAsync(ParseId(environmentId), context.RequestAborted).ConfigureAwait(false);
        context.Request.CheckIfMatch(environment);
        await service.StopAsync(environment, context.RequestAborted).ConfigureAwait(false);
        var deployments = await service.DeploymentsAsync(environment.Id, context.RequestAborted).ConfigureAwait(false);
        context.Response.SetETag(environment);
        return Results.Ok(Show(environment, await service.ClockAsync(context.RequestAborted).ConfigureAwait(false), (deployments.Count > 0 ? deployments[0] : null)));
    }

    private static async Task<IResult> KeepAsync(string environmentId, HttpContext context, EnvironmentService service)
    {
        var environment = await service.GetRequiredAsync(ParseId(environmentId), context.RequestAborted).ConfigureAwait(false);
        context.Request.CheckIfMatch(environment);
        var request = await context.Request.ReadFromJsonAsync<KeepEnvironment>(context.RequestAborted).ConfigureAwait(false)
            ?? throw new EolentValidationException([new ValidationItem("Eolent.Validation.Malformed")]);
        await service.KeepAsync(environment, request, context.RequestAborted).ConfigureAwait(false);
        var deployments = await service.DeploymentsAsync(environment.Id, context.RequestAborted).ConfigureAwait(false);
        context.Response.SetETag(environment);
        return Results.Ok(Show(environment, await service.ClockAsync(context.RequestAborted).ConfigureAwait(false), (deployments.Count > 0 ? deployments[0] : null), await service.LinksAsync(environment, context.RequestAborted).ConfigureAwait(false)));
    }

    private static async Task<IResult> ReleaseAsync(string environmentId, HttpContext context, EnvironmentService service)
    {
        var environment = await service.GetRequiredAsync(ParseId(environmentId), context.RequestAborted).ConfigureAwait(false);
        context.Request.CheckIfMatch(environment);
        await service.ReleaseAsync(environment, context.RequestAborted).ConfigureAwait(false);
        var deployments = await service.DeploymentsAsync(environment.Id, context.RequestAborted).ConfigureAwait(false);
        context.Response.SetETag(environment);
        return Results.Ok(Show(environment, await service.ClockAsync(context.RequestAborted).ConfigureAwait(false), (deployments.Count > 0 ? deployments[0] : null), await service.LinksAsync(environment, context.RequestAborted).ConfigureAwait(false)));
    }

    private static readonly System.Text.Json.JsonSerializerOptions ReportJson = new(System.Text.Json.JsonSerializerDefaults.Web);

    private static async Task<IResult> TestEngineAsync(HttpContext context, EnvironmentMaintenance maintenance)
    {
        var result = await maintenance.TestEngineAsync(context.RequestAborted).ConfigureAwait(false);
        return Results.Ok(new EngineTestResponse(result.Success, result.ErrorCode, result.Disks));
    }

    private static async Task<IResult> EngineReportAsync(HttpContext context, EnvironmentService service)
    {
        var report = await service.EngineReportAsync(context.RequestAborted).ConfigureAwait(false);
        if (report is null)
        {
            return Results.Ok(new EngineReportResponse(null, null, [], [], null, null, null, null));
        }

        static List<ReportItem> Items(string json) => System.Text.Json.JsonSerializer.Deserialize<List<ReportItem>>(json, ReportJson) ?? [];
        return Results.Ok(new EngineReportResponse(
            report.RanAt,
            report.EngineError,
            [.. Items(report.OnlyInEngineJson).Select(static i => new EngineOnlyItemResponse(i.Kind, i.Name))],
            [.. Items(report.OnlyInRecordsJson).Where(static i => i.EnvironmentId is not null).Select(static i => new RecordsOnlyItemResponse(i.Kind, i.Name, i.EnvironmentId!.Value))],
            report.PrunedAt,
            report.PruneError,
            report.DiskPercent is { } percent ? new EngineDiskResponse(report.DiskMount ?? string.Empty, report.DiskUsedGb ?? 0, report.DiskTotalGb ?? 0, percent, report.DiskWarning) : null,
            report.DiskError));
    }

    private static async Task<IResult> DeploymentLogAsync(string environmentId, string deploymentId, HttpContext context, EnvironmentService service)
    {
        var deployment = await service.DeploymentAsync(ParseId(environmentId), ParseId(deploymentId), context.RequestAborted).ConfigureAwait(false) ?? throw EolentException.NotFound();
        return Results.Ok(new DeploymentLogResponse(deployment.LogTail, deployment.LogTailClearedAt));
    }

    private static async Task<IResult> PreviewAsync(string environmentId, HttpContext context, EnvironmentService service)
    {
        var environment = await service.GetRequiredAsync(ParseId(environmentId), context.RequestAborted).ConfigureAwait(false);
        var preview = await service.PreviewAsync(environment, context.RequestAborted).ConfigureAwait(false);
        return Results.Ok(ShowPreview(preview));
    }

    private static PreviewResponse ShowPreview(EnvironmentPreview preview)
        => new PreviewResponse(preview.Compose, preview.Digest, [.. preview.Slots.Select(static s => new SlotResponse(s.Component, s.RefKind, s.ProjectKey, s.Branch, s.Commit, s.PullRequestId, s.PullRequestNumber, s.PullRequestTitle, s.Pinned, s.ProjectId))]);

    private static async Task<IResult> PreviewWithAsync(string environmentId, HttpContext context, EnvironmentService service)
    {
        var environment = await service.GetRequiredAsync(ParseId(environmentId), context.RequestAborted).ConfigureAwait(false);
        var request = await context.Request.ReadFromJsonAsync<RedeployEnvironment>(context.RequestAborted).ConfigureAwait(false) ?? new RedeployEnvironment(null);
        var preview = await service.PreviewAsync(environment, request.Components, context.RequestAborted).ConfigureAwait(false);
        return Results.Ok(ShowPreview(preview));
    }

    private static async Task<IResult> ExtendAsync(string environmentId, HttpContext context, EnvironmentService service)
    {
        var environment = await service.GetRequiredAsync(ParseId(environmentId), context.RequestAborted).ConfigureAwait(false);
        context.Request.CheckIfMatch(environment);
        var request = await context.Request.ReadFromJsonAsync<ExtendEnvironment>(context.RequestAborted).ConfigureAwait(false)
            ?? throw new EolentValidationException([new ValidationItem("Eolent.Validation.Malformed")]);
        await service.ExtendAsync(environment, request, context.RequestAborted).ConfigureAwait(false);
        var deployments = await service.DeploymentsAsync(environment.Id, context.RequestAborted).ConfigureAwait(false);
        context.Response.SetETag(environment);
        return Results.Ok(Show(environment, await service.ClockAsync(context.RequestAborted).ConfigureAwait(false), (deployments.Count > 0 ? deployments[0] : null)));
    }

    private static async Task<IResult> StartAsync(string environmentId, HttpContext context, EnvironmentService service)
    {
        var environment = await service.GetRequiredAsync(ParseId(environmentId), context.RequestAborted).ConfigureAwait(false);
        context.Request.CheckIfMatch(environment);
        var request = await context.Request.ReadFromJsonAsync<StartEnvironment>(context.RequestAborted).ConfigureAwait(false) ?? new StartEnvironment(null);
        var deployment = await service.StartAsync(environment, request, context.RequestAborted).ConfigureAwait(false);
        context.Response.SetETag(environment);
        return Results.Ok(Show(environment, await service.ClockAsync(context.RequestAborted).ConfigureAwait(false), deployment, await service.LinksAsync(environment, context.RequestAborted).ConfigureAwait(false)));
    }

    private static async Task<IResult> DestroyAsync(string environmentId, HttpContext context, EnvironmentService service)
    {
        var environment = await service.GetRequiredAsync(ParseId(environmentId), context.RequestAborted).ConfigureAwait(false);
        context.Request.CheckIfMatch(environment);
        await service.DestroyAsync(environment, context.RequestAborted).ConfigureAwait(false);
        var deployments = await service.DeploymentsAsync(environment.Id, context.RequestAborted).ConfigureAwait(false);
        context.Response.SetETag(environment);
        return Results.Ok(Show(environment, await service.ClockAsync(context.RequestAborted).ConfigureAwait(false), (deployments.Count > 0 ? deployments[0] : null)));
    }

    private static async Task<IResult> OptionsAsync(HttpContext context, EnvironmentService service)
        => Results.Ok(new DeployOptionListResponse(await service.OptionsAsync(context.RequestAborted).ConfigureAwait(false)));

    // An id that is not a UUID names nothing, like an id of another tenant: the same 404.
    private static Guid ParseId(string text) => Guid.TryParse(text, out var id) ? id : throw EolentException.NotFound();
}
