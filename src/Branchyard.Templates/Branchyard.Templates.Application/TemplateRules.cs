using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.RegularExpressions;
using FluentValidation;

namespace Branchyard.Templates.Application;

/// <summary>What a client sends to create a template (PRD T1). The pool can be given now or later.</summary>
/// <param name="Name">The display name.</param>
/// <param name="Description">What the system is, or null.</param>
/// <param name="HostNames">The pool of host names in order, or null for an empty pool.</param>
public sealed record CreateTemplate(string Name, string? Description, IReadOnlyList<string>? HostNames);

/// <summary>A JSON Merge Patch of a template: an absent property is left alone. The pool is replaced as a whole (ERD HostName).</summary>
public sealed class UpdateTemplate
{
    /// <summary>The new name.</summary>
    public string? Name { get; init; }

    /// <summary>The new description; to clear it, send null (it is then in <see cref="Cleared"/>).</summary>
    public string? Description { get; init; }

    /// <summary>The new pool, whole, or null to leave it alone.</summary>
    public IReadOnlyList<string>? HostNames { get; init; }

    /// <summary>The wire names of the properties that were sent as null.</summary>
    [System.Text.Json.Serialization.JsonIgnore]
    public IReadOnlySet<string> Cleared { get; init; } = new HashSet<string>();
}

/// <summary>The lengths and limits of the columns (ERD section 3, PRD C1).</summary>
public static partial class TemplateLimits
{
    /// <summary>The longest name.</summary>
    public const int Name = 100;

    /// <summary>The longest description.</summary>
    public const int Description = 1000;

    /// <summary>The longest host name (PRD C1).</summary>
    public const int HostName = 20;

    /// <summary>The most names in a pool: a pool is a few names, and a bound keeps an edit one small transaction.</summary>
    public const int HostNames = 50;

    /// <summary>Whether <paramref name="name"/> is lower-case letters and digits only, 1 to <see cref="HostName"/> of them (PRD C1).</summary>
    public static bool IsHostName(string? name) => name is not null && name.Length is >= 1 and <= HostName && HostNamePattern().IsMatch(name);

    [GeneratedRegex("^[a-z0-9]+\\z", RegexOptions.CultureInvariant)]
    private static partial Regex HostNamePattern();
}

/// <summary>The rules of the pool, shared by a new template and a change.</summary>
internal static class HostNameRules
{
    internal static void Apply<T>(AbstractValidator<T> validator, System.Linq.Expressions.Expression<Func<T, IReadOnlyList<string>?>> pool)
    {
        validator.RuleFor(pool).Must(static l => l is null || l.Count <= TemplateLimits.HostNames).WithMessage("A pool has too many names.");
        validator.RuleFor(pool).Must(static l => l is null || l.All(TemplateLimits.IsHostName)).WithMessage("A host name is lower-case letters and digits, at most 20.");
        validator.RuleFor(pool).Must(static l => l is null || l.Distinct(StringComparer.Ordinal).Count() == l.Count).WithMessage("A host name is in the pool once.");
    }
}

/// <summary>The rules of a new template.</summary>
public sealed class CreateTemplateValidator : AbstractValidator<CreateTemplate>
{
    /// <summary>Creates the validator.</summary>
    public CreateTemplateValidator()
    {
        RuleFor(static e => e.Name).NotEmpty().MaximumLength(TemplateLimits.Name);
        RuleFor(static e => e.Description).MaximumLength(TemplateLimits.Description);
        HostNameRules.Apply(this, static e => e.HostNames);
    }
}

/// <summary>The rules of a change of a template.</summary>
public sealed class UpdateTemplateValidator : AbstractValidator<UpdateTemplate>
{
    /// <summary>Creates the validator.</summary>
    public UpdateTemplateValidator()
    {
        When(static e => e.Name is not null, () => RuleFor(static e => e.Name!).NotEmpty().MaximumLength(TemplateLimits.Name));
        RuleFor(static e => e.Description).MaximumLength(TemplateLimits.Description);
        HostNameRules.Apply(this, static e => e.HostNames);
    }
}
