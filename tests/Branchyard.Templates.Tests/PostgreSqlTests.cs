using System;
using System.Collections.Generic;
using System.Threading.Tasks;
using Branchyard.Templates.Domain;
using Branchyard.Templates.Infrastructure;
using Eolent.Kernel.Data;
using Eolent.Kernel.Data.PostgreSql;
using Eolent.Kernel.Persistence;
using Eolent.Kernel.Tenants;
using Eolent.Kernel.Testing.Data.PostgreSql;
using Microsoft.EntityFrameworkCore;

namespace Branchyard.Templates.Tests;

/// <summary>The context of the module's model on its own: the application owns the migrations, the tests build the schema from the model.</summary>
public sealed class DataContext(DbContextOptions<DataContext> options, IEnumerable<IModuleModel> models)
    : EolentDbContext(options, new AmbientTenantContext(), null, models);

/// <summary>One PostgreSQL server in Docker for all tests of the collection and a database of its own per test.</summary>
public sealed class PostgreSqlFixture : IAsyncLifetime, IAsyncDisposable
{
    private readonly PostgreSqlTestServer _server = new();

    public Task InitializeAsync() => _server.StartAsync();

    public async Task DisposeAsync() => await _server.DisposeAsync();

    ValueTask IAsyncDisposable.DisposeAsync() => _server.DisposeAsync();

    public string ConnectionString(string name) => _server.Database(name, static connectionString =>
    {
        var builder = new DbContextOptionsBuilder<DataContext>();
        builder.UseEolentPostgreSql(connectionString);
        using var context = new DataContext(builder.Options, [new TemplateModel()]);
        context.Database.EnsureCreated();
    });
}

[CollectionDefinition("postgresql")]
public sealed class PostgreSqlGroup : ICollectionFixture<PostgreSqlFixture>
{
}

/// <summary>What the database itself enforces for the module (ERD sections 2 and 3), on a real PostgreSQL: unique keys, the composite foreign key, check constraints and queries that must translate.</summary>
[Collection("postgresql")]
[Trait("Category", "Database")]
public sealed class PostgreSqlTests(PostgreSqlFixture fixture)
{
    private static readonly Guid TenantA = Guid.Parse("aaaaaaaa-0000-4000-8000-000000000001");
    private static readonly Guid TenantB = Guid.Parse("bbbbbbbb-0000-4000-8000-000000000002");
    private static readonly DateTimeOffset Now = new(2026, 12, 13, 10, 0, 0, TimeSpan.Zero);

    private DataContext Open(string database)
    {
        var builder = new DbContextOptionsBuilder<DataContext>();
        builder.UseEolentPostgreSql(fixture.ConnectionString(database));
        return new DataContext(builder.Options, [new TemplateModel()]);
    }

    private static Template NewTemplate(string name = "Web shop", params string[] hostNames)
    {
        var template = new Template { Id = Guid.CreateVersion7(), Name = name, NameKey = ComparisonKey.Of(name), CreatedAt = Now, UpdatedAt = Now };
        template.SetHostNames(hostNames, Guid.CreateVersion7, Now);
        return template;
    }

    private static async Task SaveAsync(DataContext context, params object[] entities)
    {
        context.AddRange(entities);
        await context.SaveChangesAsync();
    }

    private static async Task<string> ConstraintAsync(Func<Task> action)
    {
        var failure = await Assert.ThrowsAnyAsync<Exception>(action);
        Assert.True(failure is DbUpdateException or UniqueViolationException, failure.ToString());
        return failure.ToString();
    }

    [Fact]
    [Trait("requirement", "T1")]
    public async Task The_name_is_unique_per_tenant_and_another_tenant_may_use_it()
    {
        var database = nameof(The_name_is_unique_per_tenant_and_another_tenant_may_use_it);
        using (AmbientTenantContext.Use(TenantA))
        {
            await using var context = Open(database);
            await SaveAsync(context, NewTemplate());
            await using var second = Open(database);
            Assert.Contains("IX_templates_templates_TenantId_NameKey", await ConstraintAsync(() => SaveAsync(second, NewTemplate("WEB SHOP"))), StringComparison.Ordinal);
        }

        using (AmbientTenantContext.Use(TenantB))
        {
            await using var context = Open(database);
            await SaveAsync(context, NewTemplate());
        }
    }

    [Fact]
    [Trait("requirement", "C9")]
    public async Task A_host_name_belongs_to_one_template_per_tenant()
    {
        var database = nameof(A_host_name_belongs_to_one_template_per_tenant);
        using (AmbientTenantContext.Use(TenantA))
        {
            await using var context = Open(database);
            await SaveAsync(context, NewTemplate("First", "shopa"));
            await using var second = Open(database);
            Assert.Contains("IX_templates_host_names_TenantId_Name", await ConstraintAsync(() => SaveAsync(second, NewTemplate("Second", "shopa"))), StringComparison.Ordinal);
        }

        using (AmbientTenantContext.Use(TenantB))
        {
            await using var context = Open(database);
            await SaveAsync(context, NewTemplate("First", "shopa"));
        }
    }

    [Fact]
    [Trait("requirement", "K4")]
    public async Task The_store_reads_the_pool_in_order_finds_owners_and_an_edit_moves_the_version()
    {
        var database = nameof(The_store_reads_the_pool_in_order_finds_owners_and_an_edit_moves_the_version);
        using var scope = AmbientTenantContext.Use(TenantA);
        var template = NewTemplate("Web shop", "shopc", "shopa", "shopb");
        var other = NewTemplate("Blog", "blog");
        await using (var context = Open(database))
        {
            await SaveAsync(context, template, other);
        }

        await using var read = Open(database);
        var store = new EfTemplateStore(read);
        Assert.Equal(["shopc", "shopa", "shopb"], await store.GetHostNamesAsync(template.Id, default));
        Assert.Null(await store.GetHostNamesAsync(Guid.NewGuid(), default));
        var owners = await store.FindHostNameOwnersAsync(["shopa", "blog", "free"], template.Id, default);
        Assert.Equal(other.Id, Assert.Single(owners).Value);

        var loaded = (await store.GetAsync(template.Id, default))!;
        var version = loaded.Version;
        loaded.SetHostNames(["shopb", "shopd"], Guid.CreateVersion7, Now.AddMinutes(1));
        loaded.UpdatedAt = Now.AddMinutes(1);
        await read.SaveChangesAsync();

        await using var after = Open(database);
        var reloaded = (await new EfTemplateStore(after).GetAsync(template.Id, default))!;
        Assert.NotEqual(version, reloaded.Version);
        Assert.Equal(["shopb", "shopd"], reloaded.HostNameList());
    }

    [Fact]
    [Trait("requirement", "K1")]
    public async Task A_search_and_a_page_translate()
    {
        var database = nameof(A_search_and_a_page_translate);
        using var scope = AmbientTenantContext.Use(TenantA);
        await using (var context = Open(database))
        {
            await SaveAsync(context, NewTemplate("Web shop", "shopa"), NewTemplate("Blog", "blog"));
        }

        await using var search = Open(database);
        var found = await new EfTemplateStore(search).SearchAsync("WEB", 10, default);
        Assert.Equal("Web shop", Assert.Single(found).Name);
        Assert.Equal(["shopa"], Assert.Single(found).HostNameList());

        await using var list = Open(database);
        var page = await new EfTemplateStore(list).ListAsync(1, null, default);
        Assert.Single(page.Items);
        Assert.True(page.HasMore);
        Assert.Equal(2, await new EfTemplateStore(list).CountAsync(default));
    }

    [Fact]
    [Trait("requirement", "T2")]
    public async Task The_status_is_one_of_its_set()
    {
        using var scope = AmbientTenantContext.Use(TenantA);
        await using var context = Open(nameof(The_status_is_one_of_its_set));
        var template = NewTemplate();
        template.Status = "gone";
        Assert.Contains("ck_templates_templates_status", await ConstraintAsync(() => SaveAsync(context, template)), StringComparison.Ordinal);
    }
}
