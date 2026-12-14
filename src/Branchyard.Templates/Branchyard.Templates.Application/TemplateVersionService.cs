using System;
using System.Collections.Generic;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using Branchyard.Sources.Contracts;
using Branchyard.Templates.Application.Checking;
using Branchyard.Templates.Domain;
using Eolent.Kernel.Errors;
using Eolent.Kernel.Identifiers;
using Eolent.Kernel.Outbox;
using Eolent.Kernel.Persistence;

namespace Branchyard.Templates.Application;

/// <summary>A request to start a draft: its own text, or a copy of another version of the same template (PRD V5). Exactly one of the two.</summary>
/// <param name="Text">The text of the new draft.</param>
/// <param name="CopyFromVersionId">The version of the same template whose text starts the draft.</param>
public sealed record CreateVersion(string? Text, Guid? CopyFromVersionId);

/// <summary>A request to replace the text of a draft (PRD V2).</summary>
/// <param name="Text">The new text.</param>
public sealed record ReplaceDraft(string? Text);

/// <summary>Limits of the stored text.</summary>
public static class VersionLimits
{
    /// <summary>The longest text a request may carry, in characters (UTF-16 units). The checker refuses more than 65,000 Unicode characters (PRD C10) and a draft with errors can be saved, so this only keeps a request from filling the database.</summary>
    public const int MaxText = 200_000;

    /// <summary>The most versions a list of one template returns.</summary>
    public const int MaxList = 200;
}

/// <summary>A version with the errors the text has now: a draft is checked again against the template's current pool, a frozen one has none.</summary>
/// <param name="Version">The version with its components.</param>
/// <param name="Errors">Every error of the text, each with its path (PRD V1).</param>
public sealed record VersionView(TemplateVersion Version, IReadOnlyList<CheckError> Errors);

/// <summary>The use cases of versions: saving, replacing, discarding and copying a draft (PRD V1, V2, V5, X1). Publishing and retiring come in a later change.</summary>
public sealed class TemplateVersionService
{
    private readonly ITemplateVersionStore _versions;
    private readonly ITemplateStore _templates;
    private readonly IUnitOfWork _unit;
    private readonly IIdGenerator _ids;
    private readonly TimeProvider _time;
    private readonly CheckerLimits _limits;
    private readonly IProjectLookup _projects;
    private readonly IOutbox _outbox;

    /// <summary>Creates the service.</summary>
    public TemplateVersionService(ITemplateVersionStore versions, ITemplateStore templates, IUnitOfWork unit, IIdGenerator ids, TimeProvider time, CheckerLimits limits, IProjectLookup projects, IOutbox outbox)
    {
        ArgumentNullException.ThrowIfNull(projects);
        ArgumentNullException.ThrowIfNull(outbox);
        ArgumentNullException.ThrowIfNull(versions);
        ArgumentNullException.ThrowIfNull(templates);
        ArgumentNullException.ThrowIfNull(unit);
        ArgumentNullException.ThrowIfNull(ids);
        ArgumentNullException.ThrowIfNull(time);
        ArgumentNullException.ThrowIfNull(limits);
        (_versions, _templates, _unit, _ids, _time, _limits, _projects, _outbox) = (versions, templates, unit, ids, time, limits, projects, outbox);
    }

    /// <summary>Starts the draft of a template (PRD V1, V2, V5). A deactivated template accepts no new version (T2).</summary>
    public async Task<VersionView> CreateDraftAsync(Guid templateId, CreateVersion request, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);
        if ((request.Text is null) == (request.CopyFromVersionId is null))
        {
            throw new EolentValidationException([new ValidationItem("Templates.Version.TextOrCopy", "/text")]);
        }

        var template = await _templates.GetAsync(templateId, cancellationToken).ConfigureAwait(false) ?? throw EolentException.NotFound();
        if (!template.IsActive)
        {
            throw EolentException.Of("Templates.Template.Deactivated", 409);
        }

        if (await _versions.FindDraftAsync(templateId, cancellationToken).ConfigureAwait(false) is { } existing)
        {
            throw DraftExists(existing.Id);
        }

        var text = request.Text;
        if (request.CopyFromVersionId is { } sourceId)
        {
            var source = await _versions.GetAsync(sourceId, cancellationToken).ConfigureAwait(false);
            text = source is not null && source.TemplateId == templateId ? source.DefinitionText : throw EolentException.NotFound();
        }

        RequireText(text);
        var now = _time.GetUtcNow();
        var version = new TemplateVersion { Id = _ids.NewId(), TemplateId = templateId, State = VersionState.Draft, CreatedAt = now, UpdatedAt = now };
        var check = Apply(version, text!, template.HostNames.Count, now);
        _versions.Add(version);
        await CommitAsync(cancellationToken).ConfigureAwait(false);
        return new VersionView(version, check.Errors);
    }

    /// <summary>One version with its components; a draft is checked again against the template's current pool, so the errors shown are the ones it has now.</summary>
    public async Task<VersionView> GetAsync(Guid id, CancellationToken cancellationToken)
    {
        var version = await GetRequiredAsync(id, cancellationToken).ConfigureAwait(false);
        if (!version.IsDraft)
        {
            return new VersionView(version, []);
        }

        var pool = await _templates.GetHostNamesAsync(version.TemplateId, cancellationToken).ConfigureAwait(false) ?? [];
        return new VersionView(version, TemplateChecker.Check(version.DefinitionText, pool.Count, _limits).Errors);
    }

    /// <summary>One tracked version, or <see cref="EolentException.NotFound"/> (an id of another tenant is the same 404).</summary>
    public async Task<TemplateVersion> GetRequiredAsync(Guid id, CancellationToken cancellationToken)
        => await _versions.GetAsync(id, cancellationToken).ConfigureAwait(false) ?? throw EolentException.NotFound();

    /// <summary>The versions of a template, the draft first, then the numbered ones newest first.</summary>
    public async Task<IReadOnlyList<TemplateVersion>> ListAsync(Guid templateId, CancellationToken cancellationToken)
    {
        _ = await _templates.GetAsync(templateId, cancellationToken).ConfigureAwait(false) ?? throw EolentException.NotFound();
        return await _versions.ListAsync(templateId, VersionLimits.MaxList, cancellationToken).ConfigureAwait(false);
    }

    /// <summary>Replaces the text of a draft (PRD V2). The caller has already checked the version (PRD X1). Only a draft changes (V3).</summary>
    public async Task<VersionView> ReplaceAsync(TemplateVersion version, ReplaceDraft request, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(version);
        ArgumentNullException.ThrowIfNull(request);
        RequireDraft(version);
        RequireText(request.Text);
        var pool = await _templates.GetHostNamesAsync(version.TemplateId, cancellationToken).ConfigureAwait(false) ?? [];
        CheckResult check;
        if (request.Text == version.DefinitionText)
        {
            // The text is the same: the version stays unless the pool changed what the check says,
            // in which case the stored error count and components are brought up to date.
            check = TemplateChecker.Check(version.DefinitionText, pool.Count, _limits);
            if (check.Errors.Count != version.ErrorCount)
            {
                check = Apply(version, request.Text!, pool.Count, _time.GetUtcNow());
            }
        }
        else
        {
            check = Apply(version, request.Text!, pool.Count, _time.GetUtcNow());
        }

        await CommitAsync(cancellationToken).ConfigureAwait(false);
        return new VersionView(version, check.Errors);
    }

    /// <summary>Discards a draft with its components (PRD V2). A published or retired version is never deleted (ERD section 6).</summary>
    public async Task DiscardAsync(TemplateVersion version, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(version);
        RequireDraft(version);
        _versions.Remove(version);
        await CommitAsync(cancellationToken).ConfigureAwait(false);
    }

    /// <summary>
    /// Publishes a draft (PRD V3): the text is checked again against the template's current pool, every build component's repository is resolved through
    /// <c>sources</c> to one active project (PRD C3), and the version is frozen with the next number and the SHA-256 of its exact text. Any error refuses it and changes nothing.
    /// The caller has already checked the version (PRD X1). There is one draft per template, so two publishes cannot race for a number; the unique index is the backstop.
    /// </summary>
    public async Task<VersionView> PublishAsync(TemplateVersion version, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(version);
        RequireDraft(version);
        var template = await _templates.GetAsync(version.TemplateId, cancellationToken).ConfigureAwait(false) ?? throw EolentException.NotFound();
        if (!template.IsActive)
        {
            throw EolentException.Of("Templates.Template.Deactivated", 409);
        }

        var check = TemplateChecker.Check(version.DefinitionText, template.HostNames.Count, _limits);
        if (!check.IsValid)
        {
            throw new EolentValidationException([.. check.Errors.Select(static e => new ValidationItem(e.Code, Pointer(e.Path)))]);
        }

        var projects = new Dictionary<string, Guid>(StringComparer.Ordinal);
        var errors = new List<ValidationItem>();
        foreach (var component in check.Definition!.Components.Where(static c => c.Kind == "build"))
        {
            var (hostKey, repoKey) = SplitProjectKey(component.ProjectKey!);
            var resolution = await _projects.ResolveByKeyAsync(hostKey, repoKey, null, cancellationToken).ConfigureAwait(false);
            var path = $"/components/{component.Name}/project";
            switch (resolution)
            {
                case { Outcome: ProjectResolutionOutcome.Found, Project: { State: "active" } project }:
                    projects[component.Name] = project.Id;
                    break;
                case { Outcome: ProjectResolutionOutcome.Found }:
                    errors.Add(new ValidationItem("Templates.Publish.ProjectDeactivated", path));
                    break;
                case { Outcome: ProjectResolutionOutcome.Ambiguous }:
                    errors.Add(new ValidationItem("Templates.Publish.ProjectAmbiguous", path));
                    break;
                default:
                    errors.Add(new ValidationItem("Templates.Publish.ProjectNotFound", path));
                    break;
            }
        }

        if (errors.Count > 0)
        {
            throw new EolentValidationException(errors);
        }

        var now = _time.GetUtcNow();
        if (version.ErrorCount != 0)
        {
            // The pool grew since the last save: the stored check is brought up to date before it is frozen.
            Apply(version, version.DefinitionText, template.HostNames.Count, now);
        }

        var number = await _versions.LastNumberAsync(version.TemplateId, cancellationToken).ConfigureAwait(false) + 1;
        version.Publish(number, Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(version.DefinitionText))), projects, now);
        _outbox.Publish(TemplatesEvents.VersionPublished, new VersionEventData(version.TemplateId, version.Id, number), version.Id.ToString());
        await CommitAsync(cancellationToken).ConfigureAwait(false);
        return new VersionView(version, []);
    }

    /// <summary>Retires a published version (PRD V4). A draft or an already retired version is refused; the version is kept.</summary>
    public async Task<VersionView> RetireAsync(TemplateVersion version, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(version);
        if (version.State != VersionState.Published)
        {
            throw EolentException.Of("Templates.Version.NotPublished", 409, ("state", version.State));
        }

        version.Retire(_time.GetUtcNow());
        _outbox.Publish(TemplatesEvents.VersionRetired, new VersionEventData(version.TemplateId, version.Id, version.Number!.Value), version.Id.ToString());
        await CommitAsync(cancellationToken).ConfigureAwait(false);
        return new VersionView(version, []);
    }

    private static string Pointer(string path) => path.Length == 0 ? string.Empty : "/" + path.Replace('.', '/');

    private static (string HostKey, string RepoKey) SplitProjectKey(string key)
    {
        var slash = key.IndexOf('/', StringComparison.Ordinal);
        return (key[..slash], key[(slash + 1)..]);
    }

    private static void RequireDraft(TemplateVersion version)
    {
        if (!version.IsDraft)
        {
            throw EolentException.Of("Templates.Version.NotDraft", 409, ("state", version.State));
        }
    }

    private static void RequireText(string? text)
    {
        if (text is null)
        {
            throw new EolentValidationException([ValidationItem.Required("/text")]);
        }

        if (text.Length > VersionLimits.MaxText)
        {
            throw new EolentValidationException([new ValidationItem("Templates.Version.TextTooLong", "/text")]);
        }
    }

    private static EolentException DraftExists(Guid draftId) => EolentException.Of("Templates.Version.DraftExists", 409, ("draftId", draftId));

    // Checks the text and makes the draft hold it with the outcome (PRD V1: a draft with errors is saved, it only cannot be published).
    private CheckResult Apply(TemplateVersion version, string text, int poolSize, DateTimeOffset now)
    {
        var check = TemplateChecker.Check(text, poolSize, _limits);
        var definition = check.Definition;
        version.Replace(
            text,
            check.Errors.Count,
            definition?.DatabaseEngine,
            definition?.DatabaseNamePattern,
            definition is null ? [] : Components(version.Id, definition, now),
            now);
        return check;
    }

    private List<Component> Components(Guid versionId, TemplateDefinition definition, DateTimeOffset now)
    {
        var rows = definition.Components.Select(c => new Component
        {
            Id = _ids.NewId(),
            VersionId = versionId,
            Name = c.Name,
            Position = c.Position,
            Kind = c.Kind,
            ProjectKey = c.ProjectKey,
            Image = c.Image,
            Dockerfile = c.Dockerfile,
            BuildContext = c.BuildContext,
            Command = c.Command,
            Port = c.Port,
            IsExposed = c.IsExposed,
            IsOneTime = c.IsOneTime,
            MemoryLimitMb = c.MemoryLimitMb,
            CpuLimit = c.CpuLimit,
            CreatedAt = now,
            UpdatedAt = now,
        }).ToList();
        var byName = rows.ToDictionary(static r => r.Name, StringComparer.Ordinal);
        foreach (var (row, c) in rows.Zip(definition.Components))
        {
            for (var i = 0; i < c.Environment.Count; i++)
            {
                row.Settings.Add(new ComponentSetting { Id = _ids.NewId(), ComponentId = row.Id, Name = c.Environment[i].Name, ValueTemplate = c.Environment[i].ValueTemplate, Position = i, CreatedAt = now, UpdatedAt = now });
            }

            foreach (var target in c.After.Distinct(StringComparer.Ordinal))
            {
                row.Waits.Add(new ComponentWait { Id = _ids.NewId(), ComponentId = row.Id, WaitsForId = byName[target].Id, CreatedAt = now, UpdatedAt = now });
            }
        }

        return rows;
    }

    private async Task CommitAsync(CancellationToken cancellationToken)
    {
        try
        {
            await _unit.CommitAsync(cancellationToken).ConfigureAwait(false);
        }
        catch (UniqueViolationException failure) when (failure.ConstraintName?.Contains("draft", StringComparison.Ordinal) == true)
        {
            // Two requests raced past the check: the unique index of the ERD (one draft per template, PRD V2) decided.
            throw EolentException.Of("Templates.Version.DraftExists", 409);
        }
    }
}
