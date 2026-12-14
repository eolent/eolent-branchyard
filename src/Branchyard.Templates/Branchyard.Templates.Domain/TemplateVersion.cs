using System;
using System.Collections.Generic;
using System.Linq;
using Eolent.Kernel.Audit;
using Eolent.Kernel.Domain;
using Eolent.Kernel.Tenants;

namespace Branchyard.Templates.Domain;

/// <summary>The states of a version (PRD section 5).</summary>
public static class VersionState
{
    /// <summary>Being edited: at most one per template, can have errors, can be replaced or discarded.</summary>
    public const string Draft = "draft";

    /// <summary>Frozen and numbered; it never changes again (PRD V3).</summary>
    public const string Published = "published";

    /// <summary>No new environment may start from it; never deleted (PRD V4).</summary>
    public const string Retired = "retired";
}

/// <summary>One text description of a template (PRD section 3, ERD "TemplateVersion"). Only a draft changes; the rules of the other states are in the use cases.</summary>
public sealed class TemplateVersion : ITenantScoped, IVersioned
{
    /// <summary>The identifier, a UUIDv7 from <c>IIdGenerator</c>.</summary>
    public Guid Id { get; set; }

    /// <summary>The tenant the row belongs to; the data layer stamps it.</summary>
    public Guid TenantId { get; set; }

    /// <summary>The template it belongs to (same module, so a real key).</summary>
    public Guid TemplateId { get; set; }

    /// <summary>The state, see <see cref="VersionState"/>.</summary>
    public string State { get; set; } = VersionState.Draft;

    /// <summary>Null while a draft; the next number of the template when published (PRD V3).</summary>
    public int? Number { get; set; }

    /// <summary>The text exactly as saved (PRD V5).</summary>
    public string DefinitionText { get; set; } = string.Empty;

    /// <summary>SHA-256 of the text, set when published (PRD V3).</summary>
    public string? DefinitionDigest { get; set; }

    /// <summary>The engine of the database, set by the checker when the text has no errors; publishing requires it.</summary>
    public string? DatabaseEngine { get; set; }

    /// <summary>The database name pattern, with <c>{{env}}</c> in it (PRD C8), or null.</summary>
    public string? DatabaseNamePattern { get; set; }

    /// <summary>How many errors the last check found; 0 for a draft that can be published.</summary>
    public int ErrorCount { get; set; }

    /// <summary>When it was published, or null.</summary>
    public DateTimeOffset? PublishedAt { get; set; }

    /// <summary>When it was retired, or null.</summary>
    public DateTimeOffset? RetiredAt { get; set; }

    /// <summary>The parsed components of the last check without errors (a draft with errors has none), in start order.</summary>
    public List<Component> Components { get; set; } = [];

    /// <summary>When the row was created.</summary>
    public DateTimeOffset CreatedAt { get; set; }

    /// <summary>The concurrency token; the data layer sets it.</summary>
    [AuditIgnore]
    public string Version { get; set; } = string.Empty;

    /// <summary>Bookkeeping that changes with every change.</summary>
    [AuditIgnore]
    public DateTimeOffset UpdatedAt { get; set; }

    /// <summary>Whether it is still being edited.</summary>
    public bool IsDraft => State == VersionState.Draft;

    /// <summary>
    /// Makes the draft hold <paramref name="text"/> and the outcome of its check: the number of errors, the database and the
    /// components (empty when there are errors). Only a draft changes (PRD V3).
    /// </summary>
    public void Replace(string text, int errorCount, string? databaseEngine, string? databaseNamePattern, IEnumerable<Component> components, DateTimeOffset now)
    {
        ArgumentNullException.ThrowIfNull(text);
        ArgumentNullException.ThrowIfNull(components);
        if (!IsDraft)
        {
            throw new InvalidOperationException("Only a draft can change.");
        }

        DefinitionText = text;
        ErrorCount = errorCount;
        DatabaseEngine = databaseEngine;
        DatabaseNamePattern = databaseNamePattern;

        Components.Clear();
        Components.AddRange(components);
        UpdatedAt = now;
    }

    /// <summary>Freezes the draft (PRD V3): it gets its number, the digest of its text and the time. <paramref name="projects"/> maps a component's name to the <c>sources</c> project it resolved to (PRD C3).</summary>
    public void Publish(int number, string digest, IReadOnlyDictionary<string, Guid> projects, DateTimeOffset now)
    {
        ArgumentException.ThrowIfNullOrEmpty(digest);
        ArgumentNullException.ThrowIfNull(projects);
        if (!IsDraft)
        {
            throw new InvalidOperationException("Only a draft can be published.");
        }

        if (ErrorCount != 0 || DatabaseEngine is null)
        {
            throw new InvalidOperationException("A draft with errors cannot be published.");
        }

        foreach (var component in Components.Where(static c => c.Kind == "build"))
        {
            component.ProjectId = projects[component.Name];
            component.UpdatedAt = now;
        }

        State = VersionState.Published;
        Number = number;
        DefinitionDigest = digest;
        PublishedAt = now;
        UpdatedAt = now;
    }

    /// <summary>Retires a published version (PRD V4): no new environment may start from it. Nothing leaves <c>retired</c>.</summary>
    public void Retire(DateTimeOffset now)
    {
        if (State != VersionState.Published)
        {
            throw new InvalidOperationException("Only a published version can be retired.");
        }

        State = VersionState.Retired;
        RetiredAt = now;
        UpdatedAt = now;
    }
}

/// <summary>One component of a version (ERD "Component"): the parsed form of the text, kept so it can be queried.</summary>
public sealed class Component : ITenantScoped
{
    /// <summary>The identifier.</summary>
    public Guid Id { get; set; }

    /// <summary>The tenant; the data layer stamps it.</summary>
    public Guid TenantId { get; set; }

    /// <summary>The version it belongs to.</summary>
    public Guid VersionId { get; set; }

    /// <summary>Lower-case letters, digits and single hyphens, at most 30 (PRD C1).</summary>
    public string Name { get; set; } = string.Empty;

    /// <summary>The start order, from 0.</summary>
    public int Position { get; set; }

    /// <summary><c>build</c> or <c>image</c>.</summary>
    public string Kind { get; set; } = string.Empty;

    /// <summary>The <c>sources</c> project, resolved when the version is published (PRD C3); a plain column, no foreign key (ADR 0009).</summary>
    public Guid? ProjectId { get; set; }

    /// <summary><c>hostKey/repoKey</c> as written, for a build.</summary>
    public string? ProjectKey { get; set; }

    /// <summary>The image with its tag or digest, for an image (PRD C4).</summary>
    public string? Image { get; set; }

    /// <summary>The path of the Dockerfile in the repository, or null for the default.</summary>
    public string? Dockerfile { get; set; }

    /// <summary>The build context in the repository, or null for the default.</summary>
    public string? BuildContext { get; set; }

    /// <summary>The command that replaces the image's, or null.</summary>
    public string? Command { get; set; }

    /// <summary>The container port, or null.</summary>
    public int? Port { get; set; }

    /// <summary>Whether a browser can reach it at its own address.</summary>
    public bool IsExposed { get; set; }

    /// <summary>Whether it runs to completion and is not kept running.</summary>
    public bool IsOneTime { get; set; }

    /// <summary>The memory limit in MB (PRD C7).</summary>
    public int MemoryLimitMb { get; set; }

    /// <summary>The CPU limit (PRD C7).</summary>
    public decimal CpuLimit { get; set; }

    /// <summary>The environment settings, in the order written.</summary>
    public List<ComponentSetting> Settings { get; set; } = [];

    /// <summary>The components this one waits for.</summary>
    public List<ComponentWait> Waits { get; set; } = [];

    /// <summary>When the row was created.</summary>
    public DateTimeOffset CreatedAt { get; set; }

    /// <summary>When the row last changed.</summary>
    [AuditIgnore]
    public DateTimeOffset UpdatedAt { get; set; }

    /// <summary>The names of the settings, in order.</summary>
    public IReadOnlyList<string> SettingNames() => [.. Settings.Select(static s => s.Name)];
}

/// <summary>One environment setting of a component, with its placeholders still in it (ERD "ComponentSetting").</summary>
public sealed class ComponentSetting : ITenantScoped
{
    /// <summary>The identifier.</summary>
    public Guid Id { get; set; }

    /// <summary>The tenant; the data layer stamps it.</summary>
    public Guid TenantId { get; set; }

    /// <summary>The component it belongs to.</summary>
    public Guid ComponentId { get; set; }

    /// <summary>The name of the variable.</summary>
    public string Name { get; set; } = string.Empty;

    /// <summary>The value; may hold placeholders (PRD C6).</summary>
    public string ValueTemplate { get; set; } = string.Empty;

    /// <summary>The order the settings were written in.</summary>
    public int Position { get; set; }

    /// <summary>When the row was created.</summary>
    public DateTimeOffset CreatedAt { get; set; }

    /// <summary>When the row last changed.</summary>
    [AuditIgnore]
    public DateTimeOffset UpdatedAt { get; set; }
}

/// <summary>The <c>after</c> relation: <see cref="ComponentId"/> waits for <see cref="WaitsForId"/> (ERD "ComponentWait").</summary>
public sealed class ComponentWait : ITenantScoped
{
    /// <summary>The identifier.</summary>
    public Guid Id { get; set; }

    /// <summary>The tenant; the data layer stamps it.</summary>
    public Guid TenantId { get; set; }

    /// <summary>The component that waits.</summary>
    public Guid ComponentId { get; set; }

    /// <summary>The component it waits for; the same version, a rule of the checker (PRD C2).</summary>
    public Guid WaitsForId { get; set; }

    /// <summary>When the row was created.</summary>
    public DateTimeOffset CreatedAt { get; set; }

    /// <summary>When the row last changed.</summary>
    [AuditIgnore]
    public DateTimeOffset UpdatedAt { get; set; }
}
