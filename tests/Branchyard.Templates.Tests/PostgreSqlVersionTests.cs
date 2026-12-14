using System;
using System.Linq;
using System.Threading.Tasks;
using Branchyard.Templates.Domain;
using Eolent.Kernel.Data.PostgreSql;
using Eolent.Kernel.Tenants;
using Microsoft.EntityFrameworkCore;

namespace Branchyard.Templates.Tests;

/// <summary>What the database enforces for versions and their components (ERD section 3), and the replacement of a draft's rows, on a real PostgreSQL.</summary>
[Collection("postgresql")]
[Trait("Category", "Database")]
public sealed class PostgreSqlVersionTests(PostgreSqlFixture fixture)
{
    private static readonly Guid TenantA = Guid.Parse("aaaaaaaa-0000-4000-8000-000000000001");
    private static readonly Guid TenantB = Guid.Parse("bbbbbbbb-0000-4000-8000-000000000002");
    private static readonly DateTimeOffset Now = new(2026, 12, 14, 10, 0, 0, TimeSpan.Zero);

    private DataContext Open(string database)
    {
        var builder = new DbContextOptionsBuilder<DataContext>();
        builder.UseEolentPostgreSql(fixture.ConnectionString(database));
        return new DataContext(builder.Options, [new Infrastructure.TemplateModel()]);
    }

    private static Template NewTemplate(string name = "Web shop") => new() { Id = Guid.CreateVersion7(), Name = name, NameKey = ComparisonKey.Of(name), CreatedAt = Now, UpdatedAt = Now };

    private static TemplateVersion NewDraft(Guid templateId, params string[] components)
    {
        var version = new TemplateVersion { Id = Guid.CreateVersion7(), TemplateId = templateId, DefinitionText = "x", CreatedAt = Now, UpdatedAt = Now };
        foreach (var (name, i) in components.Select((n, i) => (n, i)))
        {
            version.Components.Add(Component(version.Id, name, i));
        }

        return version;
    }

    private static Component Component(Guid versionId, string name, int position)
    {
        var component = new Component { Id = Guid.CreateVersion7(), VersionId = versionId, Name = name, Position = position, Kind = "image", Image = "nginx:1.27", MemoryLimitMb = 512, CpuLimit = 0.5m, CreatedAt = Now, UpdatedAt = Now };
        component.Settings.Add(new ComponentSetting { Id = Guid.CreateVersion7(), ComponentId = component.Id, Name = "A", ValueTemplate = "{{env}}", Position = 0, CreatedAt = Now, UpdatedAt = Now });
        return component;
    }

    private static async Task SaveAsync(DataContext context, params object[] entities)
    {
        context.AddRange(entities);
        await context.SaveChangesAsync();
    }

    private static async Task<string> ConstraintAsync(Func<Task> action)
    {
        var failure = await Assert.ThrowsAnyAsync<Exception>(action);
        return failure.ToString();
    }

    [Fact]
    [Trait("requirement", "V2")]
    public async Task One_draft_per_template_and_another_template_may_have_its_own()
    {
        var database = nameof(One_draft_per_template_and_another_template_may_have_its_own);
        using var tenant = AmbientTenantContext.Use(TenantA);
        await using var context = Open(database);
        var (first, second) = (NewTemplate(), NewTemplate("Other"));
        await SaveAsync(context, first, second, NewDraft(first.Id), NewDraft(second.Id));

        await using var again = Open(database);
        Assert.Contains("ux_templates_versions_draft", await ConstraintAsync(() => SaveAsync(again, NewDraft(first.Id))), StringComparison.Ordinal);
    }

    [Fact]
    [Trait("requirement", "V3")]
    public async Task A_published_version_needs_a_number_a_digest_and_a_time_and_numbers_are_unique()
    {
        var database = nameof(A_published_version_needs_a_number_a_digest_and_a_time_and_numbers_are_unique);
        using var tenant = AmbientTenantContext.Use(TenantA);
        await using var context = Open(database);
        var template = NewTemplate();
        await SaveAsync(context, template);

        TemplateVersion Frozen(int? number, string? digest) => new()
        {
            Id = Guid.CreateVersion7(),
            TemplateId = template.Id,
            State = VersionState.Published,
            Number = number,
            DefinitionText = "x",
            DefinitionDigest = digest,
            DatabaseEngine = "none",
            PublishedAt = Now,
            CreatedAt = Now,
            UpdatedAt = Now,
        };

        await using (var c1 = Open(database))
        {
            Assert.Contains("ck_templates_versions_frozen", await ConstraintAsync(() => SaveAsync(c1, Frozen(null, new string('a', 64)))), StringComparison.Ordinal);
        }

        await using (var c2 = Open(database))
        {
            Assert.Contains("ck_templates_versions_frozen", await ConstraintAsync(() => SaveAsync(c2, Frozen(1, null))), StringComparison.Ordinal);
        }

        await using (var c3 = Open(database))
        {
            await SaveAsync(c3, Frozen(1, new string('a', 64)), Frozen(2, new string('b', 64)));
        }

        await using var c4 = Open(database);
        Assert.Contains("ux_templates_versions_number", await ConstraintAsync(() => SaveAsync(c4, Frozen(2, new string('c', 64)))), StringComparison.Ordinal);
    }

    [Fact]
    [Trait("requirement", "V3")]
    public async Task A_published_version_needs_a_database_and_has_no_errors_and_a_draft_has_no_number()
    {
        var database = nameof(A_published_version_needs_a_database_and_has_no_errors_and_a_draft_has_no_number);
        using var tenant = AmbientTenantContext.Use(TenantA);
        await using var context = Open(database);
        var template = NewTemplate();
        await SaveAsync(context, template);

        TemplateVersion Make(string state, string? engine, int errors, int? number, string? digest, DateTimeOffset? published, DateTimeOffset? retired) => new()
        {
            Id = Guid.CreateVersion7(),
            TemplateId = template.Id,
            State = state,
            Number = number,
            DefinitionText = "x",
            DefinitionDigest = digest,
            DatabaseEngine = engine,
            ErrorCount = errors,
            PublishedAt = published,
            RetiredAt = retired,
            CreatedAt = Now,
            UpdatedAt = Now,
        };

        await using (var a = Open(database))
        {
            Assert.Contains("ck_templates_versions_database", await ConstraintAsync(() => SaveAsync(a, Make("published", null, 0, 1, "d", Now, null))), StringComparison.Ordinal);
        }

        await using (var b = Open(database))
        {
            Assert.Contains("ck_templates_versions_errors", await ConstraintAsync(() => SaveAsync(b, Make("published", "none", 2, 1, "d", Now, null))), StringComparison.Ordinal);
        }

        await using (var c = Open(database))
        {
            Assert.Contains("ck_templates_versions_frozen", await ConstraintAsync(() => SaveAsync(c, Make("draft", null, 0, 1, null, null, null))), StringComparison.Ordinal);
        }

        await using (var d = Open(database))
        {
            Assert.Contains("ck_templates_versions_retired", await ConstraintAsync(() => SaveAsync(d, Make("retired", "none", 0, 1, "d", Now, null))), StringComparison.Ordinal);
        }

        await using var e = Open(database);
        Assert.Contains("ck_templates_versions_state", await ConstraintAsync(() => SaveAsync(e, Make("frozen", "none", 0, 1, "d", Now, null))), StringComparison.Ordinal);
    }

    [Fact]
    [Trait("requirement", "C1")]
    public async Task A_component_name_is_unique_in_a_version_and_the_shape_of_a_component_is_checked()
    {
        var database = nameof(A_component_name_is_unique_in_a_version_and_the_shape_of_a_component_is_checked);
        using var tenant = AmbientTenantContext.Use(TenantA);
        await using var context = Open(database);
        var template = NewTemplate();
        var version = NewDraft(template.Id, "api");
        await SaveAsync(context, template, version);

        await using (var a = Open(database))
        {
            Assert.Contains("IX_templates_components_TenantId_VersionId_Name", await ConstraintAsync(() => SaveAsync(a, Component(version.Id, "api", 1))), StringComparison.Ordinal);
        }

        await using (var b = Open(database))
        {
            var build = Component(version.Id, "build", 1);
            build.Kind = "build";
            Assert.Contains("ck_templates_components_source", await ConstraintAsync(() => SaveAsync(b, build)), StringComparison.Ordinal);
        }

        await using (var c = Open(database))
        {
            var exposed = Component(version.Id, "web", 2);
            exposed.IsExposed = true;
            Assert.Contains("ck_templates_components_exposed", await ConstraintAsync(() => SaveAsync(c, exposed)), StringComparison.Ordinal);
        }

        await using var d = Open(database);
        var odd = Component(version.Id, "odd", 3);
        odd.Kind = "container";
        Assert.Contains("ck_templates_components_kind", await ConstraintAsync(() => SaveAsync(d, odd)), StringComparison.Ordinal);
    }

    [Fact]
    [Trait("requirement", "C2")]
    public async Task A_component_cannot_wait_for_itself_or_twice_for_the_same_one()
    {
        var database = nameof(A_component_cannot_wait_for_itself_or_twice_for_the_same_one);
        using var tenant = AmbientTenantContext.Use(TenantA);
        await using var context = Open(database);
        var template = NewTemplate();
        var version = NewDraft(template.Id, "db", "api");
        await SaveAsync(context, template, version);
        var (db, api) = (version.Components[0], version.Components[1]);

        await using (var a = Open(database))
        {
            Assert.Contains("ck_templates_component_waits_self", await ConstraintAsync(() => SaveAsync(a, new ComponentWait { Id = Guid.CreateVersion7(), ComponentId = api.Id, WaitsForId = api.Id, CreatedAt = Now, UpdatedAt = Now })), StringComparison.Ordinal);
        }

        await using (var b = Open(database))
        {
            await SaveAsync(b, new ComponentWait { Id = Guid.CreateVersion7(), ComponentId = api.Id, WaitsForId = db.Id, CreatedAt = Now, UpdatedAt = Now });
        }

        await using var c = Open(database);
        Assert.Contains("IX_templates_component_waits_TenantId_ComponentId_WaitsForId", await ConstraintAsync(() => SaveAsync(c, new ComponentWait { Id = Guid.CreateVersion7(), ComponentId = api.Id, WaitsForId = db.Id, CreatedAt = Now, UpdatedAt = Now })), StringComparison.Ordinal);
    }

    [Fact]
    [Trait("requirement", "V2")]
    public async Task Replacing_the_rows_of_a_draft_with_the_same_names_works_in_one_save()
    {
        var database = nameof(Replacing_the_rows_of_a_draft_with_the_same_names_works_in_one_save);
        using var tenant = AmbientTenantContext.Use(TenantA);
        Guid id;
        await using (var context = Open(database))
        {
            var template = NewTemplate();
            var version = NewDraft(template.Id, "db", "api");
            var wait = new ComponentWait { Id = Guid.CreateVersion7(), ComponentId = version.Components[1].Id, WaitsForId = version.Components[0].Id, CreatedAt = Now, UpdatedAt = Now };
            version.Components[1].Waits.Add(wait);
            await SaveAsync(context, template, version);
            id = version.Id;
        }

        await using (var context = Open(database))
        {
            var version = await context.Set<TemplateVersion>().Include(static v => v.Components).ThenInclude(static c => c.Settings).Include(static v => v.Components).ThenInclude(static c => c.Waits).SingleAsync(v => v.Id == id);
            var fresh = new[] { Component(id, "db", 0), Component(id, "api", 1) };
            fresh[1].Waits.Add(new ComponentWait { Id = Guid.CreateVersion7(), ComponentId = fresh[1].Id, WaitsForId = fresh[0].Id, CreatedAt = Now, UpdatedAt = Now });
            version.Replace("y", 0, "none", null, fresh, Now);
            await context.SaveChangesAsync();
        }

        await using var read = Open(database);
        var loaded = await read.Set<TemplateVersion>().Include(static v => v.Components).ThenInclude(static c => c.Waits).SingleAsync(v => v.Id == id);
        Assert.Equal("y", loaded.DefinitionText);
        Assert.Equal(["db", "api"], loaded.Components.OrderBy(static c => c.Position).Select(static c => c.Name));
        Assert.Equal(2, await read.Set<Component>().CountAsync());
        Assert.Equal(2, await read.Set<ComponentSetting>().CountAsync());
        Assert.Equal(1, await read.Set<ComponentWait>().CountAsync());
    }

    [Fact]
    [Trait("requirement", "V2")]
    public async Task Discarding_a_draft_deletes_its_components_settings_and_waits()
    {
        var database = nameof(Discarding_a_draft_deletes_its_components_settings_and_waits);
        using var tenant = AmbientTenantContext.Use(TenantA);
        Guid id;
        await using (var context = Open(database))
        {
            var template = NewTemplate();
            var version = NewDraft(template.Id, "db", "api");
            version.Components[1].Waits.Add(new ComponentWait { Id = Guid.CreateVersion7(), ComponentId = version.Components[1].Id, WaitsForId = version.Components[0].Id, CreatedAt = Now, UpdatedAt = Now });
            await SaveAsync(context, template, version);
            id = version.Id;
        }

        await using (var context = Open(database))
        {
            var version = await context.Set<TemplateVersion>().Include(static v => v.Components).ThenInclude(static c => c.Settings).Include(static v => v.Components).ThenInclude(static c => c.Waits).SingleAsync(v => v.Id == id);
            context.Remove(version);
            await context.SaveChangesAsync();
        }

        await using var read = Open(database);
        Assert.Equal(0, await read.Set<TemplateVersion>().CountAsync());
        Assert.Equal(0, await read.Set<Component>().CountAsync());
        Assert.Equal(0, await read.Set<ComponentSetting>().CountAsync());
        Assert.Equal(0, await read.Set<ComponentWait>().CountAsync());
    }

    [Fact]
    public async Task A_version_of_tenant_A_is_invisible_to_tenant_B_and_a_template_with_versions_cannot_be_deleted()
    {
        var database = nameof(A_version_of_tenant_A_is_invisible_to_tenant_B_and_a_template_with_versions_cannot_be_deleted);
        Guid id;
        using (AmbientTenantContext.Use(TenantA))
        {
            await using var context = Open(database);
            var template = NewTemplate();
            var version = NewDraft(template.Id, "api");
            await SaveAsync(context, template, version);
            id = version.Id;

            await using var other = Open(database);
            other.Remove(await other.Set<Template>().SingleAsync());
            await ConstraintAsync(() => other.SaveChangesAsync());
        }

        using (AmbientTenantContext.Use(TenantB))
        {
            await using var context = Open(database);
            Assert.Equal(0, await context.Set<TemplateVersion>().CountAsync(v => v.Id == id));
            Assert.Equal(0, await context.Set<Component>().CountAsync());
        }
    }

    [Fact]
    public async Task The_versions_of_a_template_are_found_by_state_and_number()
    {
        var database = nameof(The_versions_of_a_template_are_found_by_state_and_number);
        using var tenant = AmbientTenantContext.Use(TenantA);
        await using var context = Open(database);
        var template = NewTemplate();
        var draft = NewDraft(template.Id, "api");
        TemplateVersion Frozen(int n) => new()
        {
            Id = Guid.CreateVersion7(),
            TemplateId = template.Id,
            State = "published",
            Number = n,
            DefinitionText = "x",
            DefinitionDigest = new string('a', 64),
            DatabaseEngine = "none",
            PublishedAt = Now,
            CreatedAt = Now.AddMinutes(n),
            UpdatedAt = Now,
        };

        await SaveAsync(context, template, draft, Frozen(1), Frozen(2));

        await using var read = Open(database);
        var store = new Infrastructure.EfTemplateVersionStore(read);
        var found = await store.FindDraftAsync(template.Id, default);
        var list = await store.ListAsync(template.Id, 10, default);
        Assert.Equal(draft.Id, found!.Id);
        Assert.Single(found.Components);
        Assert.Equal([null, 2, 1], list.Select(static v => v.Number));
        Assert.Equal(2, await store.LastNumberAsync(template.Id, default));
        Assert.Equal(0, await store.LastNumberAsync(Guid.CreateVersion7(), default));
    }

    [Fact]
    [Trait("requirement", "K2")]
    public async Task The_version_lookup_reads_frozen_versions_of_the_current_tenant_only()
    {
        var database = nameof(The_version_lookup_reads_frozen_versions_of_the_current_tenant_only);
        Guid templateId, publishedId, retiredId, draftId;
        using (AmbientTenantContext.Use(TenantA))
        {
            await using var context = Open(database);
            var template = NewTemplate();
            var draft = NewDraft(template.Id, "api");
            TemplateVersion Frozen(int n, string state, params string[] components)
            {
                var version = NewDraft(template.Id, components);
                (version.State, version.Number, version.DefinitionDigest, version.DatabaseEngine, version.PublishedAt) = (state, n, new string('a', 64), "none", Now);
                version.RetiredAt = state == VersionState.Retired ? Now : null;
                return version;
            }

            var retired = Frozen(1, VersionState.Retired, "api");
            var published = Frozen(2, VersionState.Published, "db", "api");
            var (db, api) = (published.Components[0], published.Components[1]);
            api.Waits.Add(new ComponentWait { Id = Guid.CreateVersion7(), ComponentId = api.Id, WaitsForId = db.Id, CreatedAt = Now, UpdatedAt = Now });
            await SaveAsync(context, template, draft, retired, published);
            (templateId, publishedId, retiredId, draftId) = (template.Id, published.Id, retired.Id, draft.Id);

            await using var read = Open(database);
            var lookup = new Application.TemplateVersionLookup(new Infrastructure.EfTemplateVersionStore(read));
            var info = await lookup.GetAsync(publishedId, default);
            Assert.NotNull(info);
            Assert.Equal(["db", "api"], info.Definition.Components.Select(static c => c.Name));
            Assert.Equal(["db"], info.Definition.Components[1].After);
            Assert.Equal("A", Assert.Single(info.Definition.Components[1].Environment).Name);
            Assert.Equal("retired", (await lookup.GetAsync(retiredId, default))!.State);
            Assert.Null(await lookup.GetAsync(draftId, default));
            Assert.Equal([publishedId], (await lookup.ListPublishedAsync(templateId, default)).Select(static v => v.Id));
            Assert.Empty(read.ChangeTracker.Entries());
        }

        using (AmbientTenantContext.Use(TenantB))
        {
            await using var read = Open(database);
            var lookup = new Application.TemplateVersionLookup(new Infrastructure.EfTemplateVersionStore(read));
            Assert.Null(await lookup.GetAsync(publishedId, default));
            Assert.Null(await lookup.GetAsync(retiredId, default));
            Assert.Empty(await lookup.ListPublishedAsync(templateId, default));
        }
    }
}
