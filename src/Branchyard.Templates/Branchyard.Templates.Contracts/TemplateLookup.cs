using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;

namespace Branchyard.Templates.Contracts;

/// <summary>What another module learns about a template: the facts it may keep a copy of in an issued document (ADR 0009, rule 4).</summary>
/// <param name="Id">The identifier.</param>
/// <param name="Name">The display name.</param>
/// <param name="State">The state: <c>active</c> or <c>deactivated</c> (PRD K1).</param>
public sealed record TemplateInfo(Guid Id, string Name, string State);

/// <summary>
/// The lookups other modules use instead of reading this module's tables (ADR 0009, rule 2): get by id, get many by ids, search (PRD K1), and the current host-name pool (PRD K4).
/// A module that stores an id of this module declares it under <c>dependencies</c> in its manifest. The lookup returns only what the current tenant owns.
/// </summary>
public interface ITemplateLookup
{
    /// <summary>The most ids <see cref="GetManyAsync"/> accepts and the most items <see cref="SearchAsync"/> returns: a larger request is refused, so no caller hands the database an unbounded query.</summary>
    public const int MaxItems = 200;

    /// <summary>One template by id, or null when the current tenant has none.</summary>
    Task<TemplateInfo?> GetAsync(Guid id, CancellationToken cancellationToken);

    /// <summary>The templates with these ids (at most <see cref="MaxItems"/> ids); an id the current tenant does not own is left out.</summary>
    Task<IReadOnlyList<TemplateInfo>> GetManyAsync(IReadOnlyCollection<Guid> ids, CancellationToken cancellationToken);

    /// <summary>The templates whose name contains the text (the case does not matter), at most <paramref name="limit"/> (1 to <see cref="MaxItems"/>).</summary>
    Task<IReadOnlyList<TemplateInfo>> SearchAsync(string text, int limit, CancellationToken cancellationToken);

    /// <summary>
    /// The template's <b>current</b> host-name pool, in order, or null when the current tenant has no such template (PRD K4). It is current, not frozen with a version: a caller that chooses a name keeps the name it chose.
    /// </summary>
    Task<IReadOnlyList<string>?> GetHostNamesAsync(Guid templateId, CancellationToken cancellationToken);
}
