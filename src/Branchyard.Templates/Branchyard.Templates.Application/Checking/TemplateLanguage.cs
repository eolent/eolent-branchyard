using System.Collections.Generic;

namespace Branchyard.Templates.Application.Checking;

/// <summary>
/// The template language: the settings a text may use, and nothing else (PRD C5). The checker refuses every other
/// setting as unknown, so a text can never say privileged mode, a host path, host networking, a published host port or
/// the container engine's socket. A new setting is a change of the product: add it here, to the checker and to the
/// renderer's golden files together.
/// </summary>
public static class TemplateLanguage
{
    /// <summary>The settings of the top level of a text.</summary>
    public static readonly IReadOnlyList<string> TopLevel = ["name", "hostNames", "database", "components"];

    /// <summary>The settings of <c>database</c>.</summary>
    public static readonly IReadOnlyList<string> Database = ["engine", "name"];

    /// <summary>The settings of one component.</summary>
    public static readonly IReadOnlyList<string> Component = ["once", "project", "image", "dockerfile", "context", "command", "port", "expose", "memory", "cpu", "after", "env"];

    /// <summary>The longest name of a component (PRD C1).</summary>
    public const int ComponentNameLength = 30;

    /// <summary>The most components in one version.</summary>
    public const int MaxComponents = 30;

    /// <summary>The most settings in one component's <c>env</c>.</summary>
    public const int MaxEnvironmentSettings = 100;

    /// <summary>The longest name of an environment variable.</summary>
    public const int EnvironmentNameLength = 200;

    /// <summary>The longest value of an environment variable (ERD ComponentSetting).</summary>
    public const int EnvironmentValueLength = 2000;

    /// <summary>The longest command (ERD Component.command).</summary>
    public const int CommandLength = 1000;

    /// <summary>The longest path in a repository, and the longest image name (ERD Component).</summary>
    public const int PathLength = 300;

    /// <summary>The longest repository key <c>hostKey/repoKey</c> (ERD Component.projectKey).</summary>
    public const int ProjectKeyLength = 400;

    /// <summary>The longest database name pattern (ERD TemplateVersion).</summary>
    public const int DatabaseNameLength = 100;

    /// <summary>The longest name of a generated secret.</summary>
    public const int SecretNameLength = 30;
}
