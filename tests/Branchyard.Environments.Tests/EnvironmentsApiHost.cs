using System;
using System.Collections.Generic;
using System.Linq;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using Branchyard.Environments.Api;
using Eolent.Kernel.AspNetCore;
using Eolent.Kernel.Authorization;
using Eolent.Kernel.Data;
using Eolent.Kernel.Modules;
using Eolent.Kernel.Settings;
using Eolent.Kernel.Tenants;
using Eolent.Kernel.Testing;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.TestHost;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

namespace Branchyard.Environments.Tests;

/// <summary>
/// The Environments module in a real pipeline: tenancy, authentication with test tokens, permissions, problem details, ETags, idempotency and the data layer on the in-memory provider. Two tenants, an
/// administrator in each (every permission of the installed modules) and a user of tenant A with no grants. Register here what the module's handlers need beyond the kernel (another module it depends
/// on, a service of the host): `eolent entity add` writes this file only when it is missing.
/// </summary>
public sealed class EnvironmentsApiHost : IAsyncDisposable
{
    /// <summary>The first tenant.</summary>
    public static readonly Guid TenantA = Guid.Parse("aaaaaaaa-0000-4000-8000-000000000001");

    /// <summary>The second tenant.</summary>
    public static readonly Guid TenantB = Guid.Parse("bbbbbbbb-0000-4000-8000-000000000002");

    /// <summary>The administrator of tenant A.</summary>
    public static readonly Guid AdminA = Guid.Parse("aaaaaaaa-0000-4000-8000-0000000000aa");

    /// <summary>The administrator of tenant B.</summary>
    public static readonly Guid AdminB = Guid.Parse("bbbbbbbb-0000-4000-8000-0000000000bb");

    /// <summary>A user of tenant A with no role and no grant.</summary>
    public static readonly Guid NoRoleA = Guid.Parse("aaaaaaaa-0000-4000-8000-0000000000cc");

    private readonly WebApplication _app;

    /// <summary>The engine the worker talks to.</summary>
    internal RecordingEngine Engine { get; } = new();
    private readonly TestTokenIssuer _issuer = new();

    private sealed class Context(DbContextOptions<Context> options, ITenantContext tenant, IModuleCatalog catalog, IEnumerable<IModuleModel> models)
        : EolentDbContext(options, tenant, catalog, models);

    private sealed class Tenants : ITenantDirectory
    {
        private static readonly TenantInfo[] All = [new(TenantA, "alpha", TenantStatus.Active, "Alpha"), new(TenantB, "beta", TenantStatus.Active, "Beta")];

        public Task<TenantInfo?> FindByIdAsync(Guid id, CancellationToken cancellationToken) => Task.FromResult(All.FirstOrDefault(t => t.Id == id));

        public Task<TenantInfo?> FindBySlugAsync(string slug, CancellationToken cancellationToken) => Task.FromResult(All.FirstOrDefault(t => t.Slug == slug));
    }

    /// <summary>Builds and starts the host.</summary>
    public EnvironmentsApiHost()
    {
        var builder = WebApplication.CreateBuilder();
        builder.WebHost.UseTestServer();
        builder.Logging.ClearProviders();
        builder.Services.AddEolent(static modules => modules.AddModule(new Branchyard.Sources.Api.SourcesModule()).AddModule(new Branchyard.Templates.Api.TemplatesModule()).AddModule(new EnvironmentsModule()));
        builder.Services.AddEolentTenancy();
        builder.Services.AddSingleton<ITenantDirectory, Tenants>();
        builder.Services.AddEolentAuthorization();
        var grants = new InMemoryGrantStore();
        grants.Set(AdminA, TenantA, true);
        grants.Set(AdminB, TenantB, true);
        builder.Services.AddSingleton<IGrantStore>(grants);
        builder.Services.AddSingleton<IFeatureOverrideStore, InMemoryFeatureOverrideStore>();
        builder.Services.AddSingleton<ISettingStore, InMemorySettingStore>();
        builder.Services.AddEolentSettings();
        builder.Services.AddEolentListQueries();
        var database = Guid.NewGuid().ToString();
        builder.Services.AddEolentData<Context>((_, options) => options.UseInMemoryDatabase(database));
        builder.Services.AddEolentTestAuthentication(_issuer);

        // The modules this one depends on, through their Contracts only, and an engine that records instead of deploying.
        var templates = new Templates();
        builder.Services.AddSingleton<Branchyard.Templates.Contracts.ITemplateLookup>(templates);
        builder.Services.AddSingleton<Branchyard.Templates.Contracts.ITemplateVersionLookup>(templates);
        var sources = new Sources();
        builder.Services.AddSingleton<Branchyard.Sources.Contracts.IProjectLookup>(sources);
        builder.Services.AddSingleton<Branchyard.Sources.Contracts.IPullRequestLookup>(sources);
        builder.Services.AddSingleton<Branchyard.Sources.Contracts.IBranchLookup>(sources);
        builder.Services.AddSingleton<Application.IEnvironmentSecrets, PlainSecrets>();
        builder.Services.AddSingleton<Application.IEnvironmentsConfiguration, Configuration>();
        builder.Services.AddSingleton<Application.Engine.IEnvironmentEngine>(Engine);
        _app = builder.Build();
        _app.UseEolentProblemDetails();
        _app.UseRouting();
        _app.UseAuthentication();
        _app.UseEolentAuthenticationCheck();
        _app.UseEolentTenancy();
        _app.UseEolentAuthorization();
        _app.MapEolentEnvironments();
        _app.StartAsync().GetAwaiter().GetResult();
    }

    /// <summary>A client that sends the token of <paramref name="subject"/>, a user of <paramref name="tenant"/>.</summary>
    public HttpClient Client(Guid subject, Guid tenant)
    {
        var client = _app.GetTestClient();
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", _issuer.Issue(new TestPrincipal("test", subject, tenant)));
        return client;
    }

    /// <summary>Adds rows in <paramref name="tenant"/> straight through the data layer (the tenant is stamped, the version set): rows a test needs before it calls the API.</summary>
    public async Task InTenantAsync(Guid tenant, Action<EolentDbContext> add)
    {
        ArgumentNullException.ThrowIfNull(add);
        using var scope = AmbientTenantContext.Use(tenant);
        await using var services = _app.Services.CreateAsyncScope();
        var context = services.ServiceProvider.GetRequiredService<EolentDbContext>();
        add(context);
        await context.SaveChangesAsync();
    }

    /// <summary>Runs the worker once in <paramref name="tenant"/>, as the job would.</summary>
    internal async Task<Application.WorkResult> WorkAsync(Guid tenant)
    {
        using var scope = AmbientTenantContext.Use(tenant);
        await using var services = _app.Services.CreateAsyncScope();
        return await services.ServiceProvider.GetRequiredService<Application.EnvironmentWorker>().RunAsync(CancellationToken.None);
    }

    /// <summary>A JSON body.</summary>
    public static StringContent Json(object body, string contentType = "application/json") => new(JsonSerializer.Serialize(body), Encoding.UTF8, contentType);

    /// <summary>The JSON of a response.</summary>
    public static async Task<JsonElement> ReadAsync(HttpResponseMessage response)
    {
        ArgumentNullException.ThrowIfNull(response);
        using var document = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
        return document.RootElement.Clone();
    }

    /// <inheritdoc />
    public async ValueTask DisposeAsync()
    {
        await _app.DisposeAsync();
        _issuer.Dispose();
    }
}
