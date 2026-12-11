using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using Branchyard.Sources.Api;
using Branchyard.Sources.Application;
using Eolent.Kernel.Http;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;

namespace Branchyard.Sources.Tests;

/// <summary>How the code host client is registered with the platform.</summary>
public sealed class RegistrationTests
{
    [Fact]
    [Trait("requirement", "H8")]
    public void The_code_host_client_is_registered_without_the_private_address_check_and_with_the_platform_pipeline()
    {
        var services = new ServiceCollection();
        services.AddLogging();
        new SourcesModule().ConfigureServices(services);
        using var provider = services.BuildServiceProvider();

        // The platform keeps which clients check addresses in an internal member; this reads it, because the registration is exactly what the PRD states.
        var addresses = provider.GetRequiredService<IOptions<OutgoingAddressOptions>>().Value;
        var registered = (IDictionary<string, bool>)typeof(OutgoingAddressOptions).GetProperty("RegisteredClients", BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic)!.GetValue(addresses)!;
        Assert.False(registered["Sources.CodeHost"]); // the exception of PRD H8, which the address rules of a source replace
        Assert.IsType<Branchyard.Sources.Infrastructure.BitbucketServerClient>(provider.CreateScope().ServiceProvider.GetRequiredService<ICodeHostClient>());
    }

    [Fact]
    [Trait("requirement", "H2")]
    public void Only_the_infrastructure_layer_knows_a_products_wire_format()
    {
        var others = new[] { typeof(Branchyard.Sources.Domain.Source), typeof(ICodeHostClient), typeof(SourcesModule), typeof(Branchyard.Sources.Contracts.IProjectLookup) };
        foreach (var assembly in others.Select(static t => t.Assembly))
        {
            Assert.DoesNotContain(assembly.GetTypes(), static t => t.Name.Contains("Bitbucket", StringComparison.OrdinalIgnoreCase));
            Assert.DoesNotContain(assembly.GetReferencedAssemblies(), static a => a.Name!.Contains("Bitbucket", StringComparison.OrdinalIgnoreCase));
        }
    }
}
