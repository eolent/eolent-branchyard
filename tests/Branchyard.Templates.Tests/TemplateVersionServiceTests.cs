using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Branchyard.Templates.Application;
using Branchyard.Templates.Application.Checking;
using Branchyard.Templates.Domain;
using Eolent.Kernel.Errors;
using Eolent.Kernel.Identifiers;
using Eolent.Kernel.Persistence;

namespace Branchyard.Templates.Tests;

/// <summary>The use cases of versions with the stores replaced by lists in memory (PRD V1, V2, V5, T2): the rules are tested without a database.</summary>
public sealed class TemplateVersionServiceTests
{
    private const string Valid = """
        database: { engine: sqlserver, name: "shop_{{env}}" }
        components:
          migrator: { once: true, project: acme/shop-migrator }
          api: { after: migrator, project: acme/shop-api, port: 8080, expose: true, env: { A: "{{database.connectionString}}", B: x } }
        """;

    private const string Broken = "database: none\ncomponents:\n  api: { image: nginx }";

    private sealed class Templates : ITemplateStore
    {
        public List<Template> Rows { get; } = [];

        public Task<Template?> GetAsync(Guid id, CancellationToken cancellationToken) => Task.FromResult(Rows.SingleOrDefault(r => r.Id == id));

        public Task<IReadOnlyList<Template>> GetManyAsync(IReadOnlyCollection<Guid> ids, CancellationToken cancellationToken) => throw new NotSupportedException();

        public Task<IReadOnlyList<Template>> SearchAsync(string text, int limit, CancellationToken cancellationToken) => throw new NotSupportedException();

        public Task<Template?> FindByNameKeyAsync(string nameKey, Guid? exceptId, CancellationToken cancellationToken) => throw new NotSupportedException();

        public Task<IReadOnlyDictionary<string, Guid>> FindHostNameOwnersAsync(IReadOnlyCollection<string> names, Guid? exceptTemplateId, CancellationToken cancellationToken) => throw new NotSupportedException();

        public Task<IReadOnlyList<string>?> GetHostNamesAsync(Guid templateId, CancellationToken cancellationToken)
            => Task.FromResult(Rows.SingleOrDefault(r => r.Id == templateId)?.HostNameList());

        public Task<TemplatePage> ListAsync(int limit, TemplatePosition? after, CancellationToken cancellationToken) => throw new NotSupportedException();

        public Task<int> CountAsync(CancellationToken cancellationToken) => throw new NotSupportedException();

        public void Add(Template entity) => Rows.Add(entity);
    }

    private sealed class Versions : ITemplateVersionStore
    {
        public List<TemplateVersion> Rows { get; } = [];

        public Task<TemplateVersion?> GetAsync(Guid id, CancellationToken cancellationToken) => Task.FromResult(Rows.SingleOrDefault(r => r.Id == id));

        public Task<TemplateVersion?> FindDraftAsync(Guid templateId, CancellationToken cancellationToken) => Task.FromResult(Rows.SingleOrDefault(r => r.TemplateId == templateId && r.IsDraft));

        public Task<IReadOnlyList<TemplateVersion>> ListAsync(Guid templateId, int limit, CancellationToken cancellationToken)
            => Task.FromResult<IReadOnlyList<TemplateVersion>>([.. Rows.Where(r => r.TemplateId == templateId).OrderBy(static r => r.IsDraft ? 0 : 1).ThenByDescending(static r => r.Number).Take(limit)]);

        public void Add(TemplateVersion version) => Rows.Add(version);

        public void Remove(TemplateVersion draft) => Rows.Remove(draft);
    }

    private sealed class Unit(string? racingConstraint = null) : IUnitOfWork
    {
        public int Commits { get; private set; }

        public Task CommitAsync(CancellationToken cancellationToken)
        {
            if (racingConstraint is not null)
            {
                throw new UniqueViolationException("race") { ConstraintName = racingConstraint };
            }

            Commits++;
            return Task.CompletedTask;
        }
    }

    private sealed class Ids : IIdGenerator
    {
        public Guid NewId() => Guid.CreateVersion7();
    }

    private static readonly DateTimeOffset Now = new(2026, 12, 14, 10, 0, 0, TimeSpan.Zero);

    private static (TemplateVersionService Service, Templates Templates, Versions Versions, Unit Unit, Template Template) Create(string? racingConstraint = null, string[]? pool = null, bool active = true)
    {
        var templates = new Templates();
        var template = new Template { Id = Guid.CreateVersion7(), Name = "Web shop", NameKey = "web shop", CreatedAt = Now, UpdatedAt = Now };
        template.SetHostNames(pool ?? ["shopa"], Guid.CreateVersion7, Now);
        if (!active)
        {
            template.Deactivate();
        }

        templates.Rows.Add(template);
        var versions = new Versions();
        var unit = new Unit(racingConstraint);
        var service = new TemplateVersionService(versions, templates, unit, new Ids(), TimeProvider.System, new CheckerLimits());
        return (service, templates, versions, unit, template);
    }

    private static TemplateVersion Published(Template template, int number, string text) => new()
    {
        Id = Guid.CreateVersion7(),
        TemplateId = template.Id,
        State = VersionState.Published,
        Number = number,
        DefinitionText = text,
        DefinitionDigest = new string('a', 64),
        DatabaseEngine = "none",
        PublishedAt = Now,
        CreatedAt = Now,
        UpdatedAt = Now,
    };

    private static async Task<EolentException> RefusedAsync(Task action) => await Assert.ThrowsAsync<EolentException>(() => action);

    [Fact]
    [Trait("requirement", "V1")]
    public async Task A_draft_without_errors_keeps_its_text_and_its_parsed_components()
    {
        var (service, _, versions, unit, template) = Create();

        var view = await service.CreateDraftAsync(template.Id, new CreateVersion(Valid, null), CancellationToken.None);

        Assert.Empty(view.Errors);
        var draft = Assert.Single(versions.Rows);
        Assert.Equal(1, unit.Commits);
        Assert.Equal(VersionState.Draft, draft.State);
        Assert.Null(draft.Number);
        Assert.Equal(Valid, draft.DefinitionText);
        Assert.Equal(0, draft.ErrorCount);
        Assert.Equal("sqlserver", draft.DatabaseEngine);
        Assert.Equal("shop_{{env}}", draft.DatabaseNamePattern);
        Assert.Equal(["migrator", "api"], draft.Components.OrderBy(static c => c.Position).Select(static c => c.Name));
        var api = draft.Components.Single(static c => c.Name == "api");
        Assert.Equal(["A", "B"], api.Settings.OrderBy(static s => s.Position).Select(static s => s.Name));
        Assert.Equal(draft.Components.Single(static c => c.Name == "migrator").Id, Assert.Single(api.Waits).WaitsForId);
        Assert.Equal(8080, api.Port);
        Assert.True(api.IsExposed);
    }

    [Fact]
    [Trait("requirement", "V1")]
    public async Task A_draft_with_errors_is_saved_with_every_error_and_no_components()
    {
        var (service, _, versions, _, template) = Create();

        var view = await service.CreateDraftAsync(template.Id, new CreateVersion(Broken, null), CancellationToken.None);

        Assert.NotEmpty(view.Errors);
        var draft = Assert.Single(versions.Rows);
        Assert.Equal(Broken, draft.DefinitionText);
        Assert.Equal(view.Errors.Count, draft.ErrorCount);
        Assert.Empty(draft.Components);
        Assert.Null(draft.DatabaseEngine);
    }

    [Fact]
    [Trait("requirement", "C9")]
    public async Task The_pool_size_of_the_template_decides_whether_an_exposed_component_is_allowed()
    {
        var (service, _, _, _, template) = Create(pool: []);

        var view = await service.CreateDraftAsync(template.Id, new CreateVersion(Valid, null), CancellationToken.None);

        Assert.Contains(view.Errors, static e => e.Code == "Templates.Checker.HostNamesRequired");
    }

    [Fact]
    [Trait("requirement", "V2")]
    public async Task A_template_has_at_most_one_draft()
    {
        var (service, _, versions, _, template) = Create();
        var first = await service.CreateDraftAsync(template.Id, new CreateVersion(Valid, null), CancellationToken.None);

        var refused = await RefusedAsync(service.CreateDraftAsync(template.Id, new CreateVersion(Valid, null), CancellationToken.None));

        Assert.Equal("Templates.Version.DraftExists", refused.Code);
        Assert.Equal(409, refused.Status);
        Assert.Single(versions.Rows);
        Assert.Equal(first.Version.Id, Assert.Single(versions.Rows).Id);
    }

    [Fact]
    [Trait("requirement", "V2")]
    public async Task A_lost_race_for_the_draft_is_reported_as_DraftExists()
    {
        var (service, _, _, _, template) = Create(racingConstraint: "ux_templates_versions_draft");

        var refused = await RefusedAsync(service.CreateDraftAsync(template.Id, new CreateVersion(Valid, null), CancellationToken.None));

        Assert.Equal("Templates.Version.DraftExists", refused.Code);
    }

    [Fact]
    [Trait("requirement", "V2")]
    public async Task Replacing_the_text_of_a_draft_replaces_its_components_and_checks_again()
    {
        var (service, _, versions, unit, template) = Create();
        var created = await service.CreateDraftAsync(template.Id, new CreateVersion(Valid, null), CancellationToken.None);
        var firstIds = created.Version.Components.Select(static c => c.Id).ToList();

        var view = await service.ReplaceAsync(created.Version, new ReplaceDraft(Broken), CancellationToken.None);

        Assert.NotEmpty(view.Errors);
        Assert.Empty(versions.Rows[0].Components);
        Assert.Equal(2, unit.Commits);

        var fixedAgain = await service.ReplaceAsync(created.Version, new ReplaceDraft(Valid), CancellationToken.None);

        Assert.Empty(fixedAgain.Errors);
        Assert.Equal(2, versions.Rows[0].Components.Count);
        Assert.DoesNotContain(versions.Rows[0].Components, c => firstIds.Contains(c.Id));
        Assert.Single(versions.Rows);
    }

    [Fact]
    [Trait("requirement", "V2")]
    public async Task Saving_the_same_text_again_changes_nothing()
    {
        var (service, _, versions, _, template) = Create();
        var created = await service.CreateDraftAsync(template.Id, new CreateVersion(Valid, null), CancellationToken.None);
        var before = (created.Version.UpdatedAt, ids: created.Version.Components.Select(static c => c.Id).ToList());

        await service.ReplaceAsync(created.Version, new ReplaceDraft(Valid), CancellationToken.None);

        Assert.Equal(before.UpdatedAt, versions.Rows[0].UpdatedAt);
        Assert.Equal(before.ids, versions.Rows[0].Components.Select(static c => c.Id));
    }

    [Fact]
    [Trait("requirement", "V2")]
    public async Task Saving_the_same_text_after_the_pool_changed_updates_the_stored_check()
    {
        var (service, templates, versions, _, template) = Create();
        var created = await service.CreateDraftAsync(template.Id, new CreateVersion(Valid, null), CancellationToken.None);
        Assert.Equal(0, versions.Rows[0].ErrorCount);

        templates.Rows[0].SetHostNames([], Guid.CreateVersion7, Now);
        var view = await service.ReplaceAsync(created.Version, new ReplaceDraft(Valid), CancellationToken.None);

        Assert.NotEmpty(view.Errors);
        Assert.Equal(view.Errors.Count, versions.Rows[0].ErrorCount);
    }

    [Fact]
    [Trait("requirement", "V2")]
    public async Task A_draft_can_be_discarded_and_then_a_new_one_started()
    {
        var (service, _, versions, _, template) = Create();
        var created = await service.CreateDraftAsync(template.Id, new CreateVersion(Valid, null), CancellationToken.None);

        await service.DiscardAsync(created.Version, CancellationToken.None);

        Assert.Empty(versions.Rows);
        await service.CreateDraftAsync(template.Id, new CreateVersion(Broken, null), CancellationToken.None);
        Assert.Single(versions.Rows);
    }

    [Fact]
    [Trait("requirement", "V3")]
    public async Task A_published_version_can_neither_be_replaced_nor_discarded()
    {
        var (service, _, versions, _, template) = Create();
        var published = Published(template, 1, Valid);
        versions.Rows.Add(published);

        var replace = await RefusedAsync(service.ReplaceAsync(published, new ReplaceDraft(Broken), CancellationToken.None));
        var discard = await RefusedAsync(service.DiscardAsync(published, CancellationToken.None));

        Assert.Equal("Templates.Version.NotDraft", replace.Code);
        Assert.Equal("Templates.Version.NotDraft", discard.Code);
        Assert.Equal(Valid, published.DefinitionText);
        Assert.Contains(published, versions.Rows);
    }

    [Fact]
    [Trait("requirement", "V5")]
    public async Task A_version_is_copied_into_a_new_draft_with_its_exact_text()
    {
        var (service, _, versions, _, template) = Create();
        var published = Published(template, 1, Valid);
        versions.Rows.Add(published);

        var view = await service.CreateDraftAsync(template.Id, new CreateVersion(null, published.Id), CancellationToken.None);

        Assert.Equal(Valid, view.Version.DefinitionText);
        Assert.True(view.Version.IsDraft);
        Assert.NotEqual(published.Id, view.Version.Id);
        Assert.Equal(2, versions.Rows.Count);
    }

    [Fact]
    [Trait("requirement", "V5")]
    public async Task A_copy_is_refused_when_the_template_has_a_draft_and_the_draft_is_not_touched()
    {
        var (service, _, versions, _, template) = Create();
        var published = Published(template, 1, Valid);
        versions.Rows.Add(published);
        var draft = await service.CreateDraftAsync(template.Id, new CreateVersion(Broken, null), CancellationToken.None);

        var refused = await RefusedAsync(service.CreateDraftAsync(template.Id, new CreateVersion(null, published.Id), CancellationToken.None));

        Assert.Equal("Templates.Version.DraftExists", refused.Code);
        Assert.Equal(Broken, draft.Version.DefinitionText);
    }

    [Fact]
    [Trait("requirement", "V5")]
    public async Task A_version_of_another_template_cannot_be_copied()
    {
        var (service, templates, versions, _, template) = Create();
        var other = new Template { Id = Guid.CreateVersion7(), Name = "Other", NameKey = "other", CreatedAt = Now, UpdatedAt = Now };
        templates.Rows.Add(other);
        var foreign = Published(other, 1, Valid);
        versions.Rows.Add(foreign);

        var refused = await RefusedAsync(service.CreateDraftAsync(template.Id, new CreateVersion(null, foreign.Id), CancellationToken.None));

        Assert.Equal(404, refused.Status);
    }

    [Fact]
    [Trait("requirement", "T2")]
    public async Task A_deactivated_template_accepts_no_new_version()
    {
        var (service, _, versions, _, template) = Create(active: false);

        var refused = await RefusedAsync(service.CreateDraftAsync(template.Id, new CreateVersion(Valid, null), CancellationToken.None));

        Assert.Equal("Templates.Template.Deactivated", refused.Code);
        Assert.Empty(versions.Rows);
    }

    [Fact]
    [Trait("requirement", "V1")]
    public async Task Exactly_one_of_text_and_copy_is_needed_and_a_huge_text_is_refused()
    {
        var (service, _, _, _, template) = Create();

        await Assert.ThrowsAsync<EolentValidationException>(() => service.CreateDraftAsync(template.Id, new CreateVersion(null, null), CancellationToken.None));
        await Assert.ThrowsAsync<EolentValidationException>(() => service.CreateDraftAsync(template.Id, new CreateVersion(Valid, Guid.NewGuid()), CancellationToken.None));
        await Assert.ThrowsAsync<EolentValidationException>(() => service.CreateDraftAsync(template.Id, new CreateVersion(new string('x', VersionLimits.MaxText + 1), null), CancellationToken.None));
    }

    [Fact]
    [Trait("requirement", "V1")]
    public async Task Reading_a_draft_checks_it_again_against_the_pool_the_template_has_now()
    {
        var (service, templates, _, _, template) = Create();
        var created = await service.CreateDraftAsync(template.Id, new CreateVersion(Valid, null), CancellationToken.None);
        Assert.Empty((await service.GetAsync(created.Version.Id, CancellationToken.None)).Errors);

        templates.Rows[0].SetHostNames([], Guid.CreateVersion7, Now);
        var view = await service.GetAsync(created.Version.Id, CancellationToken.None);

        Assert.Contains(view.Errors, static e => e.Code == "Templates.Checker.HostNamesRequired");
    }

    [Fact]
    public async Task The_versions_of_a_template_list_the_draft_first_then_the_numbered_ones()
    {
        var (service, _, versions, _, template) = Create();
        versions.Rows.Add(Published(template, 1, Valid));
        versions.Rows.Add(Published(template, 2, Valid));
        await service.CreateDraftAsync(template.Id, new CreateVersion(Valid, null), CancellationToken.None);

        var list = await service.ListAsync(template.Id, CancellationToken.None);

        Assert.Equal([null, 2, 1], list.Select(static v => v.Number));
    }
}
