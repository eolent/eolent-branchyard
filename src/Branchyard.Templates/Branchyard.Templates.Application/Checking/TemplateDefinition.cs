using System;
using System.Collections.Generic;

namespace Branchyard.Templates.Application.Checking;

/// <summary>How a component gets its image (ERD Component.kind).</summary>
public static class ComponentKinds
{
    /// <summary>Built from a Dockerfile in a repository.</summary>
    public const string Build = "build";

    /// <summary>Started from an image.</summary>
    public const string Image = "image";
}

/// <summary>The database engines of the language (PRD C8).</summary>
public static class DatabaseEngines
{
    /// <summary>No database.</summary>
    public const string None = "none";

    /// <summary>Microsoft SQL Server.</summary>
    public const string SqlServer = "sqlserver";

    /// <summary>All engines the product supports.</summary>
    public static readonly IReadOnlyList<string> All = [None, SqlServer];
}

/// <summary>One environment setting of a component, with its placeholders still in it (ERD ComponentSetting).</summary>
/// <param name="Name">The variable's name.</param>
/// <param name="ValueTemplate">The value; may hold placeholders (PRD C6).</param>
public sealed record EnvironmentSetting(string Name, string ValueTemplate);

/// <summary>One component of a checked text, in the form the module stores and offers (PRD K2).</summary>
/// <param name="Name">Lower-case letters, digits and single hyphens (C1).</param>
/// <param name="Position">The start order, from 0.</param>
/// <param name="Kind"><see cref="ComponentKinds.Build"/> or <see cref="ComponentKinds.Image"/>.</param>
/// <param name="ProjectKey"><c>hostKey/repoKey</c> as written, for a build; resolved at publish (C3).</param>
/// <param name="Image">The image with its tag or digest, for an image (C4).</param>
/// <param name="Dockerfile">The path of the Dockerfile in the repository, or null for the default.</param>
/// <param name="BuildContext">The build context in the repository, or null for the default.</param>
/// <param name="Command">The command that replaces the image's, or null.</param>
/// <param name="Port">The container port, or null.</param>
/// <param name="IsExposed">Whether a browser can reach it at its own address.</param>
/// <param name="IsOneTime">Whether it runs to completion and is not kept running.</param>
/// <param name="MemoryLimitMb">The memory limit in MB (C7).</param>
/// <param name="CpuLimit">The limit in CPUs (C7).</param>
/// <param name="Environment">The environment settings in the order written.</param>
/// <param name="After">The names of the components it waits for.</param>
public sealed record ComponentDefinition(
    string Name,
    int Position,
    string Kind,
    string? ProjectKey,
    string? Image,
    string? Dockerfile,
    string? BuildContext,
    string? Command,
    int? Port,
    bool IsExposed,
    bool IsOneTime,
    int MemoryLimitMb,
    decimal CpuLimit,
    IReadOnlyList<EnvironmentSetting> Environment,
    IReadOnlyList<string> After);

/// <summary>The normalised content of a text without errors: the database and the components in start order (PRD K2). The host-name pool is not part of it (K4).</summary>
/// <param name="DatabaseEngine"><see cref="DatabaseEngines.None"/> or <see cref="DatabaseEngines.SqlServer"/>.</param>
/// <param name="DatabaseNamePattern">The name pattern with <c>{{env}}</c> in it, or null when there is no database.</param>
/// <param name="Components">The components in start order.</param>
public sealed record TemplateDefinition(string DatabaseEngine, string? DatabaseNamePattern, IReadOnlyList<ComponentDefinition> Components);

/// <summary>What the checker found: every error at once (PRD V1), and the definition when there are none.</summary>
/// <param name="Errors">All errors, each with the path of its setting.</param>
/// <param name="Definition">The normalised definition; null when there is at least one error.</param>
public sealed record CheckResult(IReadOnlyList<CheckError> Errors, TemplateDefinition? Definition)
{
    /// <summary>Whether the text has no errors and can be published.</summary>
    public bool IsValid => Errors.Count == 0;
}

/// <summary>The installation's numbers for the limits of a component (PRD C7, open question 3). Defaults above the ceiling, or a limit of zero or less, are refused when it is made, so a wrong setting fails at startup and not during a check.</summary>
public sealed record CheckerLimits
{
    /// <summary>Creates the limits.</summary>
    /// <param name="defaultMemoryMb">The memory limit of a component that states none.</param>
    /// <param name="defaultCpu">The CPU limit of a component that states none.</param>
    /// <param name="maxMemoryMb">The ceiling for the memory limit.</param>
    /// <param name="maxCpu">The ceiling for the CPU limit.</param>
    public CheckerLimits(int defaultMemoryMb = 512, decimal defaultCpu = 0.5m, int maxMemoryMb = 4096, decimal maxCpu = 2m)
    {
        ArgumentOutOfRangeException.ThrowIfLessThanOrEqual(defaultMemoryMb, 0);
        ArgumentOutOfRangeException.ThrowIfLessThanOrEqual(defaultCpu, 0m);
        ArgumentOutOfRangeException.ThrowIfLessThanOrEqual(maxMemoryMb, 0);
        ArgumentOutOfRangeException.ThrowIfLessThanOrEqual(maxCpu, 0m);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(defaultMemoryMb, maxMemoryMb);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(defaultCpu, maxCpu);
        DefaultMemoryMb = defaultMemoryMb;
        DefaultCpu = defaultCpu;
        MaxMemoryMb = maxMemoryMb;
        MaxCpu = maxCpu;
    }

    /// <summary>The memory limit of a component that states none.</summary>
    public int DefaultMemoryMb { get; }

    /// <summary>The CPU limit of a component that states none.</summary>
    public decimal DefaultCpu { get; }

    /// <summary>The ceiling for the memory limit.</summary>
    public int MaxMemoryMb { get; }

    /// <summary>The ceiling for the CPU limit.</summary>
    public decimal MaxCpu { get; }
}
