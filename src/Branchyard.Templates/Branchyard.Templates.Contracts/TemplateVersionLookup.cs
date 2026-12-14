using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;

namespace Branchyard.Templates.Contracts;

/// <summary>The states of a version another module may see (PRD K1, K2): a draft is never offered.</summary>
public static class TemplateVersionStates
{
    /// <summary>Frozen and offered to new environments.</summary>
    public const string Published = "published";

    /// <summary>Frozen, readable, and offered to no new environment.</summary>
    public const string Retired = "retired";
}

/// <summary>One environment setting of a component, with its placeholders still in it (PRD C6).</summary>
/// <param name="Name">The variable's name.</param>
/// <param name="ValueTemplate">The value; may hold placeholders.</param>
public sealed record VersionSetting(string Name, string ValueTemplate);

/// <summary>One component of a published version, as the lookup offers it (PRD K2).</summary>
/// <param name="Name">The component's name (PRD C1).</param>
/// <param name="Position">The start order, from 0.</param>
/// <param name="Kind"><c>build</c> or <c>image</c>.</param>
/// <param name="ProjectId">The <c>sources</c> project a build component is built from, resolved at publish (PRD C3).</param>
/// <param name="ProjectKey"><c>hostKey/repoKey</c> as written, for a build.</param>
/// <param name="Image">The image with its tag or digest, for an image (PRD C4).</param>
/// <param name="Dockerfile">The path of the Dockerfile in the repository, or null for <c>Dockerfile</c>.</param>
/// <param name="BuildContext">The build context in the repository, or null for the repository's root.</param>
/// <param name="Command">The command that replaces the image's, or null.</param>
/// <param name="Port">The container port, or null.</param>
/// <param name="IsExposed">Whether a browser reaches it at its own address.</param>
/// <param name="IsOneTime">Whether it runs to completion and is not kept running.</param>
/// <param name="MemoryLimitMb">The memory limit in MB (PRD C7).</param>
/// <param name="CpuLimit">The CPU limit in CPUs (PRD C7).</param>
/// <param name="Environment">The environment settings in the order written.</param>
/// <param name="After">The names of the components it waits for.</param>
public sealed record VersionComponent(
    string Name,
    int Position,
    string Kind,
    Guid? ProjectId,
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
    IReadOnlyList<VersionSetting> Environment,
    IReadOnlyList<string> After);

/// <summary>The normalised definition of a published version (PRD K2): the database and the components in start order. The host-name pool is not part of it (K4).</summary>
/// <param name="DatabaseEngine"><c>none</c> or <c>sqlserver</c>.</param>
/// <param name="DatabaseNamePattern">The database name pattern with <c>{{env}}</c>, or null.</param>
/// <param name="Components">The components in start order.</param>
public sealed record VersionDefinition(string DatabaseEngine, string? DatabaseNamePattern, IReadOnlyList<VersionComponent> Components);

/// <summary>A published or retired version as another module sees it (PRD K2, K3): it never changes while the version exists.</summary>
/// <param name="Id">The version's identifier.</param>
/// <param name="TemplateId">Its template.</param>
/// <param name="Number">Its number within the template (PRD V3).</param>
/// <param name="State"><see cref="TemplateVersionStates.Published"/> or <see cref="TemplateVersionStates.Retired"/>.</param>
/// <param name="Digest">The SHA-256 of its exact text.</param>
/// <param name="Definition">The normalised definition.</param>
public sealed record TemplateVersionInfo(Guid Id, Guid TemplateId, int Number, string State, string Digest, VersionDefinition Definition);

/// <summary>The lookup of published versions (PRD K2, K3) that other modules use instead of reading this module's tables (ADR 0009). A draft is never returned.</summary>
public interface ITemplateVersionLookup
{
    /// <summary>One published or retired version, or null (a draft, an unknown id or another tenant's). A retired version stays readable (an environment made from it keeps
    /// its definition) but must never start a new environment: a caller that deploys checks <see cref="TemplateVersionInfo.State"/> is <see cref="TemplateVersionStates.Published"/>.</summary>
    Task<TemplateVersionInfo?> GetAsync(Guid versionId, CancellationToken cancellationToken);

    /// <summary>The published (not retired) versions of a template, highest number first; empty when there are none or the template is unknown.</summary>
    Task<IReadOnlyList<TemplateVersionInfo>> ListPublishedAsync(Guid templateId, CancellationToken cancellationToken);
}
