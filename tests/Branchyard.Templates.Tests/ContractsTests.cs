using System;
using System.Linq;
using System.Reflection;
using Branchyard.Templates.Contracts;

namespace Branchyard.Templates.Tests;

/// <summary>What the published Contracts package may and may not hold (PRD K1, K2, K4): no dependency, no draft, no host-name pool and no text in a definition.</summary>
public sealed class ContractsTests
{
    private static readonly Assembly Contracts = typeof(ITemplateLookup).Assembly;

    [Fact]
    [Trait("requirement", "K2")]
    public void The_contracts_depend_on_nothing_but_the_framework()
    {
        var references = Contracts.GetReferencedAssemblies().Select(static a => a.Name!).ToList();
        Assert.All(references, static name => Assert.True(name.StartsWith("System.", StringComparison.Ordinal) || name == "System.Private.CoreLib", name));
        Assert.DoesNotContain(references, static name => name.StartsWith("Eolent", StringComparison.Ordinal) || name.StartsWith("Branchyard", StringComparison.Ordinal));
    }

    [Fact]
    [Trait("requirement", "K2")]
    public void A_draft_is_never_a_state_another_module_sees()
        => Assert.Equal(["published", "retired"], typeof(TemplateVersionStates).GetFields().Select(static f => (string)f.GetRawConstantValue()!).Order());

    [Fact]
    [Trait("requirement", "K4")]
    public void A_version_carries_exactly_the_agreed_properties_and_neither_its_text_nor_the_host_name_pool()
    {
        // The properties are pinned, so a new one (a text, a pool, anything else) is a decision made in this test and in PRD K2, not something a name check can miss.
        // VersionSetting.ValueTemplate is the environment value of a component with its placeholders (PRD C6), which K2 promises; it is not the text of the definition.
        static string[] Names(Type type) => [.. type.GetProperties().Select(static p => p.Name).Order(StringComparer.Ordinal)];

        Assert.Equal(["Components", "DatabaseEngine", "DatabaseNamePattern"], Names(typeof(VersionDefinition)));
        Assert.Equal(["Definition", "Digest", "Id", "Number", "State", "TemplateId"], Names(typeof(TemplateVersionInfo)));
        Assert.Equal(["Name", "ValueTemplate"], Names(typeof(VersionSetting)));
        Assert.Equal(
            ["After", "BuildContext", "Command", "CpuLimit", "Dockerfile", "Environment", "Image", "IsExposed", "IsOneTime", "Kind", "MemoryLimitMb", "Name", "Port", "Position", "ProjectId", "ProjectKey"],
            Names(typeof(VersionComponent)));
        Assert.DoesNotContain(Contracts.GetExportedTypes().SelectMany(static t => t.GetProperties()), static p => p.Name.Contains("HostName", StringComparison.OrdinalIgnoreCase));
    }
}
