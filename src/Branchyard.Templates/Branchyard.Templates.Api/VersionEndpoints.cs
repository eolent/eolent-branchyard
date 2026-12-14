using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using Branchyard.Templates.Application;
using Eolent.Kernel.AspNetCore;
using Eolent.Kernel.Errors;
using Eolent.Kernel.Manifests;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;

namespace Branchyard.Templates.Api;

/// <summary>One error of the text with the path of its setting (PRD V1).</summary>
/// <param name="Path">The path, for example <c>components.api.after</c>; empty for the whole text.</param>
/// <param name="Code">A stable code.</param>
/// <param name="Message">What is wrong.</param>
public sealed record CheckErrorResponse(string Path, string Code, string Message);

/// <summary>One environment setting of a component.</summary>
/// <param name="Name">The variable.</param>
/// <param name="Value">The value, with its placeholders.</param>
public sealed record EnvironmentSettingResponse(string Name, string Value);

/// <summary>One parsed component of a version.</summary>
public sealed record ComponentResponse(
    string Name,
    int Position,
    string Kind,
    string? ProjectKey,
    Guid? ProjectId,
    string? Image,
    string? Dockerfile,
    string? BuildContext,
    string? Command,
    int? Port,
    bool IsExposed,
    bool IsOneTime,
    int MemoryLimitMb,
    decimal CpuLimit,
    IReadOnlyList<EnvironmentSettingResponse> Env,
    IReadOnlyList<string> After);

/// <summary>A version as the API shows it: its exact text (PRD V5), the errors it has, and its parsed components. <c>version</c> is the concurrency token.</summary>
public sealed record VersionResponse(
    Guid Id,
    Guid TemplateId,
    string State,
    int? Number,
    string Text,
    string? Digest,
    string? DatabaseEngine,
    string? DatabaseNamePattern,
    int ErrorCount,
    IReadOnlyList<CheckErrorResponse> Errors,
    IReadOnlyList<ComponentResponse> Components,
    string Version,
    DateTimeOffset CreatedAt,
    DateTimeOffset UpdatedAt,
    DateTimeOffset? PublishedAt,
    DateTimeOffset? RetiredAt);

/// <summary>A version in the list of a template: no text and no components.</summary>
public sealed record VersionSummaryResponse(Guid Id, string State, int? Number, string? Digest, int ErrorCount, string Version, DateTimeOffset CreatedAt, DateTimeOffset UpdatedAt, DateTimeOffset? PublishedAt, DateTimeOffset? RetiredAt);

/// <summary>The list of the versions of a template.</summary>
public sealed record VersionListResponse(IReadOnlyList<VersionSummaryResponse> Items);

/// <summary>The operations of versions (PRD V1 to V5), each declared once with <c>EolentOperation</c>.</summary>
public static class VersionEndpoints
{
    private const string Module = TemplatesEndpoints.Module;

    /// <summary>Maps the operations of the version.</summary>
    public static IEndpointRouteBuilder MapVersionOperations(this IEndpointRouteBuilder endpoints)
    {
        ArgumentNullException.ThrowIfNull(endpoints);
        endpoints.MapGet("/api/v1/templates/{templateId}/versions", (Func<string, HttpContext, TemplateVersionService, Task<IResult>>)ListAsync)
            .RequirePermission("Templates.Templates.Read")
            .EolentOperation(Module, "templatesVersionsList", Tenancy.TenantScoped, "TemplateVersion", "The versions of a template: the draft first, then the numbered ones, newest first.")
            .Produces<VersionListResponse>(StatusCodes.Status200OK);
        endpoints.MapPost("/api/v1/templates/{templateId}/versions", (Func<string, HttpContext, TemplateVersionService, Task<IResult>>)CreateAsync)
            .RequirePermission("Templates.Versions.Edit")
            .EolentOperation(Module, "templatesVersionsCreate", Tenancy.TenantScoped, "TemplateVersion", "Start the draft of a template from a text or from a copy of another version; refused with DraftExists when the template has a draft.")
            .Idempotent()
            .Accepts<CreateVersion>("application/json")
            .EmitsETag()
            .Produces<VersionResponse>(StatusCodes.Status201Created);
        endpoints.MapGet("/api/v1/template-versions/{versionId}", (Func<string, HttpContext, TemplateVersionService, Task<IResult>>)GetAsync)
            .RequirePermission("Templates.Templates.Read")
            .EolentOperation(Module, "templatesVersionsGet", Tenancy.TenantScoped, "TemplateVersion", "One version with its exact text, its errors and its parsed components.")
            .EmitsETag()
            .Produces<VersionResponse>(StatusCodes.Status200OK);
        endpoints.MapPut("/api/v1/template-versions/{versionId}", (Func<string, HttpContext, TemplateVersionService, Task<IResult>>)ReplaceAsync)
            .RequirePermission("Templates.Versions.Edit")
            .EolentOperation(Module, "templatesVersionsReplace", Tenancy.TenantScoped, "TemplateVersion", "Replace the text of a draft; it is checked and saved even with errors.")
            .Accepts<ReplaceDraft>("application/json")
            .RequiresIfMatch()
            .EmitsETag()
            .Produces<VersionResponse>(StatusCodes.Status200OK);
        endpoints.MapDelete("/api/v1/template-versions/{versionId}", (Func<string, HttpContext, TemplateVersionService, Task<IResult>>)DiscardAsync)
            .RequirePermission("Templates.Versions.Edit")
            .EolentOperation(Module, "templatesVersionsDiscard", Tenancy.TenantScoped, "TemplateVersion", "Discard a draft with its components; a published or retired version is never deleted.")
            .RequiresIfMatch()
            .Produces(StatusCodes.Status204NoContent);
        endpoints.MapPost("/api/v1/template-versions/{versionId}/publish", (Func<string, HttpContext, TemplateVersionService, Task<IResult>>)PublishAsync)
            .RequirePermission("Templates.Versions.Publish")
            .EolentOperation(Module, "templatesVersionsPublish", Tenancy.TenantScoped, "TemplateVersion", "Publish a draft without errors: every repository must resolve to one active project; the version is frozen with its number and digest.")
            .RequiresIfMatch()
            .EmitsETag()
            .Produces<VersionResponse>(StatusCodes.Status200OK);
        endpoints.MapPost("/api/v1/template-versions/{versionId}/retire", (Func<string, HttpContext, TemplateVersionService, Task<IResult>>)RetireAsync)
            .RequirePermission("Templates.Versions.Retire")
            .EolentOperation(Module, "templatesVersionsRetire", Tenancy.TenantScoped, "TemplateVersion", "Retire a published version: no new environment may start from it; it is kept.")
            .RequiresIfMatch()
            .EmitsETag()
            .Produces<VersionResponse>(StatusCodes.Status200OK);
        return endpoints;
    }

    private static VersionResponse Show(VersionView view)
    {
        var v = view.Version;
        var byId = v.Components.ToDictionary(static c => c.Id);
        var components = v.Components.OrderBy(static c => c.Position).Select(c => new ComponentResponse(
            c.Name,
            c.Position,
            c.Kind,
            c.ProjectKey,
            c.ProjectId,
            c.Image,
            c.Dockerfile,
            c.BuildContext,
            c.Command,
            c.Port,
            c.IsExposed,
            c.IsOneTime,
            c.MemoryLimitMb,
            c.CpuLimit,
            [.. c.Settings.OrderBy(static s => s.Position).Select(static s => new EnvironmentSettingResponse(s.Name, s.ValueTemplate))],
            [.. c.Waits.Select(w => byId[w.WaitsForId]).OrderBy(static t => t.Position).Select(static t => t.Name)])).ToList();
        return new VersionResponse(
            v.Id, v.TemplateId, v.State, v.Number, v.DefinitionText, v.DefinitionDigest, v.DatabaseEngine, v.DatabaseNamePattern, v.ErrorCount,
            [.. view.Errors.Select(static e => new CheckErrorResponse(e.Path, e.Code, e.Message))], components, v.Version, v.CreatedAt, v.UpdatedAt, v.PublishedAt, v.RetiredAt);
    }

    private static async Task<IResult> ListAsync(string templateId, HttpContext context, TemplateVersionService service)
    {
        var versions = await service.ListAsync(EndpointSupport.ParseId(templateId), context.RequestAborted).ConfigureAwait(false);
        return Results.Json(new VersionListResponse([.. versions.Select(static v => new VersionSummaryResponse(v.Id, v.State, v.Number, v.DefinitionDigest, v.ErrorCount, v.Version, v.CreatedAt, v.UpdatedAt, v.PublishedAt, v.RetiredAt))]));
    }

    private static async Task<IResult> CreateAsync(string templateId, HttpContext context, TemplateVersionService service)
    {
        var request = await context.Request.ReadFromJsonAsync<CreateVersion>(context.RequestAborted).ConfigureAwait(false)
            ?? throw new EolentValidationException([new ValidationItem("Eolent.Validation.Malformed")]);
        var view = await service.CreateDraftAsync(EndpointSupport.ParseId(templateId), request, context.RequestAborted).ConfigureAwait(false);
        context.Response.SetETag(view.Version);
        return Results.Created($"/api/v1/template-versions/{view.Version.Id}", Show(view));
    }

    private static async Task<IResult> GetAsync(string versionId, HttpContext context, TemplateVersionService service)
    {
        var view = await service.GetAsync(EndpointSupport.ParseId(versionId), context.RequestAborted).ConfigureAwait(false);
        context.Response.SetETag(view.Version);
        return Results.Ok(Show(view));
    }

    private static async Task<IResult> ReplaceAsync(string versionId, HttpContext context, TemplateVersionService service)
    {
        var version = await service.GetRequiredAsync(EndpointSupport.ParseId(versionId), context.RequestAborted).ConfigureAwait(false);

        // The precondition comes before the body is looked at (PRD X1): the second of two editors is refused, not merged.
        context.Request.CheckIfMatch(version);
        var request = await context.Request.ReadFromJsonAsync<ReplaceDraft>(context.RequestAborted).ConfigureAwait(false)
            ?? throw new EolentValidationException([new ValidationItem("Eolent.Validation.Malformed")]);
        var view = await service.ReplaceAsync(version, request, context.RequestAborted).ConfigureAwait(false);
        context.Response.SetETag(view.Version);
        return Results.Ok(Show(view));
    }

    private static async Task<IResult> DiscardAsync(string versionId, HttpContext context, TemplateVersionService service)
    {
        var version = await service.GetRequiredAsync(EndpointSupport.ParseId(versionId), context.RequestAborted).ConfigureAwait(false);
        context.Request.CheckIfMatch(version);
        await service.DiscardAsync(version, context.RequestAborted).ConfigureAwait(false);
        return Results.NoContent();
    }

    private static async Task<IResult> PublishAsync(string versionId, HttpContext context, TemplateVersionService service)
    {
        var version = await service.GetRequiredAsync(EndpointSupport.ParseId(versionId), context.RequestAborted).ConfigureAwait(false);
        context.Request.CheckIfMatch(version);
        var view = await service.PublishAsync(version, context.RequestAborted).ConfigureAwait(false);
        context.Response.SetETag(view.Version);
        return Results.Ok(Show(view));
    }

    private static async Task<IResult> RetireAsync(string versionId, HttpContext context, TemplateVersionService service)
    {
        var version = await service.GetRequiredAsync(EndpointSupport.ParseId(versionId), context.RequestAborted).ConfigureAwait(false);
        context.Request.CheckIfMatch(version);
        var view = await service.RetireAsync(version, context.RequestAborted).ConfigureAwait(false);
        context.Response.SetETag(view.Version);
        return Results.Ok(Show(view));
    }
}
