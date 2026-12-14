using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using Branchyard.Templates.Domain;

namespace Branchyard.Templates.Application;

/// <summary>The persistence the version use cases need (ERD section 5).</summary>
public interface ITemplateVersionStore
{
    /// <summary>One tracked version of the current tenant with its components, settings and waits, or null.</summary>
    Task<TemplateVersion?> GetAsync(Guid id, CancellationToken cancellationToken);

    /// <summary>The highest number given to a version of the template (PRD V3), or 0 when none was published.</summary>
    Task<int> LastNumberAsync(Guid templateId, CancellationToken cancellationToken);

    /// <summary>The draft of a template, or null (PRD V2).</summary>
    Task<TemplateVersion?> FindDraftAsync(Guid templateId, CancellationToken cancellationToken);

    /// <summary>The versions of a template without their components: the draft first, then the numbered ones, newest first; at most <paramref name="limit"/>.</summary>
    Task<IReadOnlyList<TemplateVersion>> ListAsync(Guid templateId, int limit, CancellationToken cancellationToken);

    /// <summary>One published or retired version of the current tenant with its components, settings and waits, read without tracking (PRD K2); null for a draft or an unknown id.</summary>
    Task<TemplateVersion?> FindFrozenAsync(Guid id, CancellationToken cancellationToken);

    /// <summary>The published (not retired) versions of a template with their components, settings and waits, read without tracking, highest number first; at most <paramref name="limit"/> (PRD K2).</summary>
    Task<IReadOnlyList<TemplateVersion>> ListPublishedAsync(Guid templateId, int limit, CancellationToken cancellationToken);

    /// <summary>Starts tracking a new version; the unit of work saves it.</summary>
    void Add(TemplateVersion version);

    /// <summary>Marks a draft with its components for deletion (PRD V2: a draft may be discarded).</summary>
    void Remove(TemplateVersion draft);
}
