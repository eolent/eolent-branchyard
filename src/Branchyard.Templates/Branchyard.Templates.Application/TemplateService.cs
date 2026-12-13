using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Branchyard.Templates.Contracts;
using Branchyard.Templates.Domain;
using Eolent.Kernel.Errors;
using Eolent.Kernel.Identifiers;
using Eolent.Kernel.Outbox;
using Eolent.Kernel.Persistence;
using Eolent.Kernel.Validation;

namespace Branchyard.Templates.Application;

/// <summary>The use cases of templates (PRD T1, T2, C9, K1, K4, X1). A use case validates, changes the entity and commits through the unit of work; the Api layer only translates HTTP.</summary>
public sealed class TemplateService : ITemplateLookup
{
    private readonly ITemplateStore _store;
    private readonly IUnitOfWork _unit;
    private readonly IIdGenerator _ids;
    private readonly TimeProvider _time;
    private readonly IOutbox _outbox;

    /// <summary>Creates the service.</summary>
    public TemplateService(ITemplateStore store, IUnitOfWork unit, IIdGenerator ids, TimeProvider time, IOutbox outbox)
    {
        ArgumentNullException.ThrowIfNull(store);
        ArgumentNullException.ThrowIfNull(unit);
        ArgumentNullException.ThrowIfNull(ids);
        ArgumentNullException.ThrowIfNull(time);
        ArgumentNullException.ThrowIfNull(outbox);
        (_store, _unit, _ids, _time, _outbox) = (store, unit, ids, time, outbox);
    }

    /// <summary>Creates a template (PRD T1, C9).</summary>
    public async Task<Template> CreateAsync(CreateTemplate request, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);
        new CreateTemplateValidator().Validate(request).ThrowIfInvalid();

        var now = _time.GetUtcNow();
        var template = new Template
        {
            Id = _ids.NewId(),
            Name = request.Name.Trim(),
            Description = request.Description,
            CreatedAt = now,
            UpdatedAt = now,
        };
        template.NameKey = ComparisonKey.Of(template.Name);
        var names = request.HostNames ?? [];
        await CheckUniqueAsync(template.Id, template.NameKey, names, cancellationToken).ConfigureAwait(false);
        template.SetHostNames(names, _ids.NewId, now);
        _store.Add(template);
        Publish(TemplatesEvents.TemplateCreated, template);
        await CommitAsync(cancellationToken).ConfigureAwait(false);
        return template;
    }

    /// <summary>One template with its host names; <see cref="EolentException.NotFound"/> when there is none (an id of another tenant is the same 404).</summary>
    public async Task<Template> GetRequiredAsync(Guid id, CancellationToken cancellationToken)
        => await _store.GetAsync(id, cancellationToken).ConfigureAwait(false) ?? throw EolentException.NotFound();

    /// <summary>Applies a change to a loaded template and saves it. The caller has already checked the version (PRD X1).</summary>
    public async Task UpdateAsync(Template template, UpdateTemplate change, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(template);
        ArgumentNullException.ThrowIfNull(change);
        if (change.Cleared.Contains("name"))
        {
            throw new EolentValidationException([ValidationItem.Required("/name")]);
        }

        if (change.Cleared.Contains("hostNames"))
        {
            throw new EolentValidationException([ValidationItem.Required("/hostNames")]);
        }

        new UpdateTemplateValidator().Validate(change).ThrowIfInvalid();

        var name = change.Name?.Trim() ?? template.Name;
        var nameKey = ComparisonKey.Of(name);
        var names = change.HostNames;
        var poolChanged = names is not null && !names.SequenceEqual(template.HostNameList());
        await CheckUniqueAsync(template.Id, nameKey, poolChanged ? names! : [], cancellationToken, nameChanged: nameKey != template.NameKey).ConfigureAwait(false);

        var now = _time.GetUtcNow();
        var changed = false;
        if (name != template.Name)
        {
            (template.Name, template.NameKey) = (name, nameKey);
            changed = true;
        }

        if (change.Description is not null && change.Description != template.Description)
        {
            template.Description = change.Description;
            changed = true;
        }

        if (change.Cleared.Contains("description") && template.Description is not null)
        {
            template.Description = null;
            changed = true;
        }

        if (poolChanged)
        {
            template.SetHostNames(names!, _ids.NewId, now);
            changed = true;
        }

        if (changed)
        {
            // Any change of the pool moves the template's own row too, so its version moves (ERD HostName).
            template.UpdatedAt = now;
            Publish(TemplatesEvents.TemplateUpdated, template);
        }

        await CommitAsync(cancellationToken).ConfigureAwait(false);
    }

    /// <summary>Deactivates a template (PRD T2). Deactivating a deactivated template changes nothing.</summary>
    public async Task DeactivateAsync(Template template, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(template);
        if (template.IsActive)
        {
            template.Deactivate();
            template.UpdatedAt = _time.GetUtcNow();
            Publish(TemplatesEvents.TemplateDeactivated, template);
        }

        await CommitAsync(cancellationToken).ConfigureAwait(false);
    }

    /// <summary>Reactivates a template (PRD T2).</summary>
    public async Task ReactivateAsync(Template template, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(template);
        if (!template.IsActive)
        {
            template.Reactivate();
            template.UpdatedAt = _time.GetUtcNow();
            Publish(TemplatesEvents.TemplateReactivated, template);
        }

        await CommitAsync(cancellationToken).ConfigureAwait(false);
    }

    /// <summary>A page of the list, newest first.</summary>
    public Task<TemplatePage> ListAsync(int limit, TemplatePosition? after, CancellationToken cancellationToken) => _store.ListAsync(limit, after, cancellationToken);

    /// <summary>How many templates there are.</summary>
    public Task<int> CountAsync(CancellationToken cancellationToken) => _store.CountAsync(cancellationToken);

    /// <summary>The templates whose name contains the text, for the search of the list (<c>q</c>).</summary>
    public async Task<IReadOnlyList<Template>> FindAsync(string text, int limit, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(text);
        ArgumentOutOfRangeException.ThrowIfLessThan(limit, 1);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(limit, ITemplateLookup.MaxItems);
        return await _store.SearchAsync(text, limit, cancellationToken).ConfigureAwait(false);
    }

    /// <inheritdoc />
    public async Task<TemplateInfo?> GetAsync(Guid id, CancellationToken cancellationToken)
    {
        var template = await _store.GetAsync(id, cancellationToken).ConfigureAwait(false);
        return template is null ? null : Info(template);
    }

    /// <inheritdoc />
    public async Task<IReadOnlyList<TemplateInfo>> GetManyAsync(IReadOnlyCollection<Guid> ids, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(ids);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(ids.Count, ITemplateLookup.MaxItems);
        var found = await _store.GetManyAsync(ids, cancellationToken).ConfigureAwait(false);
        return [.. found.Select(Info)];
    }

    /// <inheritdoc />
    public async Task<IReadOnlyList<TemplateInfo>> SearchAsync(string text, int limit, CancellationToken cancellationToken)
        => [.. (await FindAsync(text, limit, cancellationToken).ConfigureAwait(false)).Select(Info)];

    /// <inheritdoc />
    public Task<IReadOnlyList<string>?> GetHostNamesAsync(Guid templateId, CancellationToken cancellationToken) => _store.GetHostNamesAsync(templateId, cancellationToken);

    private static TemplateInfo Info(Template template) => new(template.Id, template.Name, template.Status);

    // PRD T1 and C9: the name is unique without regard to case, and a host name belongs to one template only. The database refuses a racing duplicate; this gives the message first.
    private async Task CheckUniqueAsync(Guid templateId, string nameKey, IReadOnlyList<string> names, CancellationToken cancellationToken, bool nameChanged = true)
    {
        var items = new List<ValidationItem>();
        if (nameChanged && await _store.FindByNameKeyAsync(nameKey, templateId, cancellationToken).ConfigureAwait(false) is { } same)
        {
            items.Add(new ValidationItem("Templates.Template.NameExists", "/name", null, new Dictionary<string, object?> { ["existingId"] = same.Id }));
        }

        if (names.Count > 0)
        {
            var owners = await _store.FindHostNameOwnersAsync(names, templateId, cancellationToken).ConfigureAwait(false);
            for (var i = 0; i < names.Count; i++)
            {
                if (owners.TryGetValue(names[i], out var owner))
                {
                    items.Add(new ValidationItem("Templates.Template.HostNameTaken", "/hostNames/" + i, null, new Dictionary<string, object?> { ["existingId"] = owner }));
                }
            }
        }

        if (items.Count > 0)
        {
            throw new EolentValidationException(items);
        }
    }

    private async Task CommitAsync(CancellationToken cancellationToken)
    {
        try
        {
            await _unit.CommitAsync(cancellationToken).ConfigureAwait(false);
        }
        catch (UniqueViolationException failure)
        {
            // Two requests raced past the check: the unique indexes of the ERD decided (PRD T1, C9). The pointer names the setting whose index fired.
            var pool = failure.ConstraintName?.Contains("host_names", StringComparison.Ordinal) == true;
            throw new EolentValidationException([new ValidationItem(pool ? "Templates.Template.HostNameTaken" : "Templates.Template.Duplicate", pool ? "/hostNames" : "/name")]);
        }
    }

    private void Publish(string type, Template template) => _outbox.Publish(type, new TemplateEventData(template.Id), template.Id.ToString());
}
