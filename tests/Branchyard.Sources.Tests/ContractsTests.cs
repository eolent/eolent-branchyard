using System;
using System.Linq;
using System.Reflection;
using Branchyard.Sources.Contracts;
using Branchyard.Sources.Domain;

namespace Branchyard.Sources.Tests;

/// <summary>What the published Contracts package may and may not hold (PRD S1, K4, H2, R8): no credential, no dependency, no wire format of a code host.</summary>
public sealed class ContractsTests
{
    private static readonly Assembly Contracts = typeof(IProjectLookup).Assembly;

    private static readonly string[] Forbidden = ["password", "credential", "secret", "token", "authorization", "authorname", "username"];

    // PRD K6: the clone credential lookup is the one exception to K4, and only its own types may name a credential.
    private static readonly Type[] CloneCredentialTypes = [typeof(ICloneCredentialLookup), typeof(CloneCredential), typeof(CloneCredentialResult), typeof(CloneCredentialOutcome)];

    [Fact]
    [Trait("requirement", "K4")]
    [Trait("requirement", "S1")]
    [Trait("requirement", "K6")]
    public void No_public_type_member_parameter_or_result_of_the_contracts_names_a_credential_or_a_person_except_the_clone_credential_lookup()
    {
        foreach (var type in Contracts.GetExportedTypes().Except(CloneCredentialTypes))
        {
            AssertClean(type.Name, type.FullName);
            foreach (var member in type.GetMembers(BindingFlags.Public | BindingFlags.Instance | BindingFlags.Static | BindingFlags.DeclaredOnly))
            {
                AssertClean(member.Name, type.FullName + "." + member.Name);
                if (member is MethodBase method)
                {
                    foreach (var parameter in method.GetParameters())
                    {
                        AssertClean(parameter.Name!, type.FullName + "." + member.Name + "(" + parameter.Name + ")");
                    }
                }
            }
        }
    }

    private static void AssertClean(string name, string? where)
    {
        // A CancellationToken is not a credential.
        var checkedName = name.Replace("cancellationToken", string.Empty, StringComparison.OrdinalIgnoreCase);
        foreach (var word in Forbidden)
        {
            Assert.False(checkedName.Contains(word, StringComparison.OrdinalIgnoreCase), $"{where} names '{word}'");
        }
    }

    [Fact]
    [Trait("requirement", "K6")]
    public void No_other_contract_type_carries_a_clone_credential_and_the_credential_never_prints_its_password()
    {
        foreach (var type in Contracts.GetExportedTypes().Except(CloneCredentialTypes))
        {
            Assert.DoesNotContain(type.GetProperties(), p => CloneCredentialTypes.Contains(p.PropertyType));
        }

        var credential = new CloneCredential("https://forge.example.test/scm/acme/api.git", "ci", "s3cret-value");
        Assert.DoesNotContain("s3cret-value", credential.ToString(), StringComparison.Ordinal);
        Assert.DoesNotContain("s3cret-value", new CloneCredentialResult(CloneCredentialOutcome.Found, credential).ToString(), StringComparison.Ordinal);
    }

    [Fact]
    [Trait("requirement", "K4")]
    public void The_contracts_depend_on_nothing_but_the_framework()
    {
        var references = Contracts.GetReferencedAssemblies().Select(static a => a.Name!).ToList();
        Assert.All(references, static name => Assert.True(name is "System.Runtime" or "System.Collections" or "System.Threading.Tasks" or "System.Linq" or "System.Private.CoreLib" || name.StartsWith("System.", StringComparison.Ordinal), name));
        Assert.DoesNotContain(references, static name => name.StartsWith("Eolent", StringComparison.Ordinal) || name.StartsWith("Branchyard", StringComparison.Ordinal));
    }

    [Fact]
    [Trait("requirement", "R8")]
    public void The_pull_request_contract_carries_no_author()
        => Assert.DoesNotContain(typeof(PullRequestInfo).GetProperties(), static p => p.Name.Contains("Author", StringComparison.OrdinalIgnoreCase));

    [Fact]
    [Trait("requirement", "S1")]
    public void Only_the_domains_source_holds_the_protected_password_and_the_events_do_not()
    {
        var eventTypes = typeof(Application.SourcesEvents).Assembly.GetTypes().Where(static t => t.Name.EndsWith("EventData", StringComparison.Ordinal)).ToList();
        Assert.NotEmpty(eventTypes);
        foreach (var type in eventTypes)
        {
            Assert.DoesNotContain(type.GetProperties(), static p => Forbidden.Any(word => p.Name.Contains(word, StringComparison.OrdinalIgnoreCase)));
        }

        Assert.NotNull(typeof(Source).GetProperty(nameof(Source.Password)));
    }
}
