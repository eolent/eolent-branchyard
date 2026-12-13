using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using Branchyard.Templates.Domain;

namespace Branchyard.Templates.Application;

/// <summary>The position after which the next page starts: the last item of the previous page.</summary>
/// <param name="CreatedAt">When the last item was created.</param>
/// <param name="Id">Its identifier, which breaks ties between items of the same instant.</param>
public sealed record TemplatePosition(DateTimeOffset CreatedAt, Guid Id);

/// <summary>A page of a list, newest first.</summary>
/// <param name="Items">The items of the page, at most the limit.</param>
/// <param name="HasMore">Whether more items follow the last one.</param>
public sealed record TemplatePage(IReadOnlyList<Template> Items, bool HasMore);

/// <summary>The persistence the use cases need. The Infrastructure layer implements it; the application layer knows nothing of the database.</summary>
public interface ITemplateStore
{
    /// <summary>One tracked template of the current tenant with its host names, or null.</summary>
    Task<Template?> GetAsync(Guid id, CancellationToken cancellationToken);

    /// <summary>The templates with these ids, with their host names (not tracked).</summary>
    Task<IReadOnlyList<Template>> GetManyAsync(IReadOnlyCollection<Guid> ids, CancellationToken cancellationToken);

    /// <summary>The templates whose name contains the text (the case does not matter), at most <paramref name="limit"/>.</summary>
    Task<IReadOnlyList<Template>> SearchAsync(string text, int limit, CancellationToken cancellationToken);

    /// <summary>The template with this name key other than <paramref name="exceptId"/>, or null (PRD T1).</summary>
    Task<Template?> FindByNameKeyAsync(string nameKey, Guid? exceptId, CancellationToken cancellationToken);

    /// <summary>Of these host names, the ones that belong to a template other than <paramref name="exceptTemplateId"/>, with that template's id (PRD C9).</summary>
    Task<IReadOnlyDictionary<string, Guid>> FindHostNameOwnersAsync(IReadOnlyCollection<string> names, Guid? exceptTemplateId, CancellationToken cancellationToken);

    /// <summary>The host names of a template in order, or null when the current tenant has no such template (PRD K4).</summary>
    Task<IReadOnlyList<string>?> GetHostNamesAsync(Guid templateId, CancellationToken cancellationToken);

    /// <summary>A page of the current tenant's templates, newest first, after <paramref name="after"/> when given.</summary>
    Task<TemplatePage> ListAsync(int limit, TemplatePosition? after, CancellationToken cancellationToken);

    /// <summary>How many templates there are.</summary>
    Task<int> CountAsync(CancellationToken cancellationToken);

    /// <summary>Starts tracking a new row; the unit of work saves it.</summary>
    void Add(Template entity);
}
