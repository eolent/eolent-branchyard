using System;

namespace Branchyard.Templates.Application;

/// <summary>The events of the module (PRD section 7). They carry ids, never the text of a definition.</summary>
public static class TemplatesEvents
{
    /// <summary>A template was created.</summary>
    public const string TemplateCreated = "templates.template.created";

    /// <summary>A template (its name, description or host-name pool) was changed.</summary>
    public const string TemplateUpdated = "templates.template.updated";

    /// <summary>A template was deactivated.</summary>
    public const string TemplateDeactivated = "templates.template.deactivated";

    /// <summary>A template was reactivated.</summary>
    public const string TemplateReactivated = "templates.template.reactivated";

    /// <summary>A version was published (PRD V3).</summary>
    public const string VersionPublished = "templates.version.published";

    /// <summary>A version was retired (PRD V4).</summary>
    public const string VersionRetired = "templates.version.retired";
}

/// <summary>The data of a template event: its id only.</summary>
/// <param name="TemplateId">The template.</param>
public sealed record TemplateEventData(Guid TemplateId);

/// <summary>The data of a version event: ids and the number, never the text (PRD section 7).</summary>
/// <param name="TemplateId">The template.</param>
/// <param name="VersionId">The version.</param>
/// <param name="Number">Its number within the template.</param>
public sealed record VersionEventData(Guid TemplateId, Guid VersionId, int Number);
