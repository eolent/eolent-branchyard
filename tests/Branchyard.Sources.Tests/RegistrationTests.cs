using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using System.Threading.Tasks;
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
    public void The_code_host_client_is_registered_with_the_private_address_check()
    {
        var services = new ServiceCollection();
        services.AddLogging();
        services.AddSingleton<Microsoft.Extensions.Hosting.IHostEnvironment>(new Microsoft.Extensions.Hosting.Internal.HostingEnvironment { EnvironmentName = "Production" });
        new SourcesModule().ConfigureServices(services);
        using var provider = services.BuildServiceProvider();

        // The platform keeps which clients check addresses in an internal member; this reads it, because the registration is exactly what the PRD states.
        var addresses = provider.GetRequiredService<IOptions<OutgoingAddressOptions>>().Value;
        var registered = (IDictionary<string, bool>)typeof(OutgoingAddressOptions).GetProperty("RegisteredClients", BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic)!.GetValue(addresses)!;
        Assert.True(registered["Sources.CodeHost"]);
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

    [Fact]
    [Trait("requirement", "H8")]
    public async Task A_private_address_that_is_not_listed_is_refused_before_any_connection_and_named_refused()
    {
        var services = new ServiceCollection();
        services.AddLogging();
        services.AddSingleton<Microsoft.Extensions.Hosting.IHostEnvironment>(new Microsoft.Extensions.Hosting.Internal.HostingEnvironment { EnvironmentName = "Production" });
        new SourcesModule().ConfigureServices(services);
        await using var provider = services.BuildServiceProvider();
        var client = provider.CreateScope().ServiceProvider.GetRequiredService<ICodeHostClient>();

        var failure = await Assert.ThrowsAsync<CodeHostException>(() => client.TestConnectionAsync(new CodeHostConnection("https://10.20.30.40", "basic", "ci", "pw"), default));
        Assert.Equal(CodeHostFailures.Refused, failure.Code);
    }
}
