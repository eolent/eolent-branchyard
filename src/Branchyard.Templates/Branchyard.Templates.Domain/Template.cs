using System;
using System.Collections.Generic;
using System.Linq;
using Eolent.Kernel.Audit;
using Eolent.Kernel.Domain;
using Eolent.Kernel.Tenants;

namespace Branchyard.Templates.Domain;

/// <summary>The states of a template (PRD section 5, T2).</summary>
public static class TemplateStatus
{
    /// <summary>Accepts versions and is offered to new environments.</summary>
    public const string Active = "active";

    /// <summary>Accepts no new version and is offered to no new environment; its versions stay readable.</summary>
    public const string Deactivated = "deactivated";
}

/// <summary>The comparison key of a name (ERD section 2): computed by the application and stored.</summary>
public static class ComparisonKey
{
    /// <summary>The key of <paramref name="text"/>: trimmed and lower case, so two names that differ only in case are the same (PRD T1).</summary>
    public static string Of(string text)
    {
        ArgumentNullException.ThrowIfNull(text);
        return text.Trim().ToLowerInvariant();
    }
}

/// <summary>A named system Branchyard can run (PRD section 3, ERD "Template"). It owns its pool of host names; its versions are another entity.</summary>
public sealed class Template : ITenantScoped, IVersioned
{
    /// <summary>The identifier, a UUIDv7 from <c>IIdGenerator</c>.</summary>
    public Guid Id { get; set; }

    /// <summary>The tenant the row belongs to; the data layer stamps it.</summary>
    public Guid TenantId { get; set; }

    /// <summary>The display name.</summary>
    public string Name { get; set; } = string.Empty;

    /// <summary>The comparison key of <see cref="Name"/> (PRD T1).</summary>
    public string NameKey { get; set; } = string.Empty;

    /// <summary>What the system is, or null.</summary>
    public string? Description { get; set; }

    /// <summary>The state, see <see cref="TemplateStatus"/>.</summary>
    public string Status { get; set; } = TemplateStatus.Active;

    /// <summary>The pool of host names (PRD C9, K4), in order. Loaded with the template; saved as a whole under the template's version.</summary>
    public List<HostName> HostNames { get; set; } = [];

    /// <summary>When the row was created.</summary>
    public DateTimeOffset CreatedAt { get; set; }

    /// <summary>The concurrency token; the data layer sets it.</summary>
    [AuditIgnore]
    public string Version { get; set; } = string.Empty;

    /// <summary>Bookkeeping that changes with every change. A change of the pool also moves it, so the template's version moves with the pool (ERD HostName).</summary>
    [AuditIgnore]
    public DateTimeOffset UpdatedAt { get; set; }

    /// <summary>Whether new versions and new environments may use the template.</summary>
    public bool IsActive => Status == TemplateStatus.Active;

    /// <summary>The names of the pool, in order.</summary>
    public IReadOnlyList<string> HostNameList() => [.. HostNames.OrderBy(static h => h.Position).Select(static h => h.Name)];

    /// <summary>Switches the template off (PRD T2).</summary>
    public void Deactivate() => Status = TemplateStatus.Deactivated;

    /// <summary>Switches the template on (PRD T2).</summary>
    public void Reactivate() => Status = TemplateStatus.Active;

    /// <summary>
    /// Makes the pool exactly <paramref name="names"/>, in that order. A name that stays keeps its row (so a rename-free edit never deletes and inserts the same unique name in one save), a name that goes is removed and a new one
    /// is added with <paramref name="newId"/>. The caller has checked the names.
    /// </summary>
    public void SetHostNames(IReadOnlyList<string> names, Func<Guid> newId, DateTimeOffset now)
    {
        ArgumentNullException.ThrowIfNull(names);
        ArgumentNullException.ThrowIfNull(newId);
        HostNames.RemoveAll(h => !names.Contains(h.Name, StringComparer.Ordinal));
        for (var i = 0; i < names.Count; i++)
        {
            var existing = HostNames.Find(h => h.Name == names[i]);
            if (existing is null)
            {
                HostNames.Add(new HostName { Id = newId(), TemplateId = Id, Name = names[i], Position = i, CreatedAt = now, UpdatedAt = now });
            }
            else if (existing.Position != i)
            {
                existing.Position = i;
                existing.UpdatedAt = now;
            }
        }
    }
}

/// <summary>One name of a template's pool (ERD "HostName").</summary>
public sealed class HostName : ITenantScoped
{
    /// <summary>The identifier.</summary>
    public Guid Id { get; set; }

    /// <summary>The tenant; the data layer stamps it.</summary>
    public Guid TenantId { get; set; }

    /// <summary>The template whose pool it is.</summary>
    public Guid TemplateId { get; set; }

    /// <summary>Lower-case letters and digits, at most 20 (PRD C1).</summary>
    public string Name { get; set; } = string.Empty;

    /// <summary>The order in the pool.</summary>
    public int Position { get; set; }

    /// <summary>When the row was created.</summary>
    public DateTimeOffset CreatedAt { get; set; }

    /// <summary>When the row last changed.</summary>
    [AuditIgnore]
    public DateTimeOffset UpdatedAt { get; set; }
}
