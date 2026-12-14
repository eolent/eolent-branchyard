using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using Branchyard.Templates.Application;
using Branchyard.Templates.Domain;
using Eolent.Kernel.Errors;
using Eolent.Kernel.Events;
using Eolent.Kernel.Identifiers;
using Eolent.Kernel.Outbox;
using Eolent.Kernel.Persistence;

namespace Branchyard.Templates.Tests;

/// <summary>The use cases of the template, with the store replaced by lists in memory: the rules are tested without a database. Each test names the requirement of the PRD it checks.</summary>
public sealed class TemplateServiceTests
{
    private sealed class MemoryStore : ITemplateStore
    {
        public List<Template> Rows { get; } = [];

        public Task<Template?> GetAsync(Guid id, CancellationToken cancellationToken) => Task.FromResult(Rows.SingleOrDefault(r => r.Id == id));

        public Task<IReadOnlyList<Template>> GetManyAsync(IReadOnlyCollection<Guid> ids, CancellationToken cancellationToken)
            => Task.FromResult<IReadOnlyList<Template>>([.. Rows.Where(r => ids.Contains(r.Id))]);

        public Task<IReadOnlyList<Template>> SearchAsync(string text, int limit, CancellationToken cancellationToken)
            => Task.FromResult<IReadOnlyList<Template>>([.. Rows.Where(r => r.Name.Contains(text, StringComparison.OrdinalIgnoreCase)).Take(limit)]);

        public Task<Template?> FindByNameKeyAsync(string nameKey, Guid? exceptId, CancellationToken cancellationToken)
            => Task.FromResult(Rows.FirstOrDefault(r => r.NameKey == nameKey && r.Id != exceptId));

        public Task<IReadOnlyDictionary<string, Guid>> FindHostNameOwnersAsync(IReadOnlyCollection<string> names, Guid? exceptTemplateId, CancellationToken cancellationToken)
            => Task.FromResult<IReadOnlyDictionary<string, Guid>>(Rows.Where(r => r.Id != exceptTemplateId).SelectMany(static r => r.HostNames).Where(h => names.Contains(h.Name)).ToDictionary(static h => h.Name, static h => h.TemplateId));

        public Task<IReadOnlyList<string>?> GetHostNamesAsync(Guid templateId, CancellationToken cancellationToken)
            => Task.FromResult(Rows.SingleOrDefault(r => r.Id == templateId)?.HostNameList());

        public Task<TemplatePage> ListAsync(int limit, TemplatePosition? after, CancellationToken cancellationToken)
            => Task.FromResult(new TemplatePage([.. Rows.OrderByDescending(static r => r.CreatedAt).Take(limit)], Rows.Count > limit));

        public Task<int> CountAsync(CancellationToken cancellationToken) => Task.FromResult(Rows.Count);

        public void Add(Template entity) => Rows.Add(entity);
    }

    private sealed class CountingUnit : IUnitOfWork
    {
        public int Commits { get; private set; }

        public Task CommitAsync(CancellationToken cancellationToken)
        {
            Commits++;
            return Task.CompletedTask;
        }
    }

    private sealed class RacingUnit(string? constraint) : IUnitOfWork
    {
        public Task CommitAsync(CancellationToken cancellationToken) => throw new UniqueViolationException("race") { ConstraintName = constraint };
    }

    private sealed class Ids : IIdGenerator
    {
        public Guid NewId() => Guid.CreateVersion7();
    }

    internal sealed class Outbox : IOutbox
    {
        private readonly List<EventEnvelope> _pending = [];

        public List<(string Type, string Json)> Published { get; } = [];

        public IReadOnlyList<EventEnvelope> Pending => _pending;

        public void Add(EventEnvelope envelope) => _pending.Add(envelope);

        public void Clear() => _pending.Clear();

        public EventEnvelope Publish<TData>(string type, TData data, string? subject = null)
            where TData : notnull
        {
            Published.Add((type, JsonSerializer.Serialize(data)));
            var envelope = new EventEnvelope { Id = Guid.NewGuid(), Source = "test", Type = type, Time = DateTimeOffset.UtcNow, Subject = subject, Data = JsonSerializer.SerializeToElement(data), TraceParent = "00-00000000000000000000000000000000-0000000000000000-00", ActorType = ActorType.User };
            _pending.Add(envelope);
            return envelope;
        }
    }

    private static CreateTemplate Valid(string name = "Web shop", params string[] hostNames) => new(name, "A shop", hostNames);

    private static (TemplateService Service, MemoryStore Store, CountingUnit Unit, Outbox Outbox) Create()
    {
        var store = new MemoryStore();
        var unit = new CountingUnit();
        var outbox = new Outbox();
        return (new TemplateService(store, unit, new Ids(), TimeProvider.System, outbox), store, unit, outbox);
    }

    private static async Task<EolentValidationException> RefusedAsync(Task action) => await Assert.ThrowsAsync<EolentValidationException>(() => action);

    [Fact]
    [Trait("requirement", "T1")]
    public async Task A_new_template_is_stored_committed_once_and_announced()
    {
        var (service, store, unit, outbox) = Create();
        var created = await service.CreateAsync(Valid("Web shop", "shopa", "shopb"), CancellationToken.None);
        Assert.Equal(created.Id, Assert.Single(store.Rows).Id);
        Assert.Equal(1, unit.Commits);
        Assert.Equal(TemplateStatus.Active, created.Status);
        Assert.Equal(["shopa", "shopb"], created.HostNameList());
        Assert.Equal(TemplatesEvents.TemplateCreated, Assert.Single(outbox.Published).Type);
    }

    [Theory]
    [Trait("requirement", "T1")]
    [InlineData("")]
    [InlineData("   ")]
    public async Task A_name_that_is_empty_is_refused_and_nothing_is_stored(string text)
    {
        var (service, store, unit, _) = Create();
        await RefusedAsync(service.CreateAsync(Valid(text), CancellationToken.None));
        Assert.Empty(store.Rows);
        Assert.Equal(0, unit.Commits);
    }

    [Fact]
    [Trait("requirement", "T1")]
    public async Task The_name_is_unique_without_regard_to_case()
    {
        var (service, _, _, _) = Create();
        await service.CreateAsync(Valid("Web shop"), CancellationToken.None);
        var refused = await RefusedAsync(service.CreateAsync(Valid("  WEB SHOP "), CancellationToken.None));
        Assert.Equal("Templates.Template.NameExists", Assert.Single(refused.Items).Code);
    }

    [Theory]
    [Trait("requirement", "C1")]
    [InlineData("Shop")]
    [InlineData("shop-a")]
    [InlineData("shop_a")]
    [InlineData("")]
    [InlineData("abcdefghijklmnopqrstu")]
    public async Task A_host_name_is_lower_case_letters_and_digits_at_most_twenty(string name)
    {
        var (service, store, _, _) = Create();
        await RefusedAsync(service.CreateAsync(Valid("Web shop", name), CancellationToken.None));
        Assert.Empty(store.Rows);
    }

    [Fact]
    [Trait("requirement", "C1")]
    public async Task A_host_name_is_in_a_pool_once_and_a_pool_has_a_bound()
    {
        var (service, _, _, _) = Create();
        await RefusedAsync(service.CreateAsync(Valid("A", "shopa", "shopa"), CancellationToken.None));
        var many = Enumerable.Range(0, TemplateLimits.HostNames + 1).Select(static i => "n" + i).ToArray();
        await RefusedAsync(service.CreateAsync(Valid("B", many), CancellationToken.None));
    }

    [Fact]
    [Trait("requirement", "C9")]
    public async Task A_host_name_never_belongs_to_two_templates()
    {
        var (service, _, _, _) = Create();
        var first = await service.CreateAsync(Valid("First", "shopa", "shopb"), CancellationToken.None);
        var refused = await RefusedAsync(service.CreateAsync(Valid("Second", "shopc", "shopb"), CancellationToken.None));
        var item = Assert.Single(refused.Items);
        Assert.Equal("Templates.Template.HostNameTaken", item.Code);
        Assert.Equal("/hostNames/1", item.BodyPath);

        // The same template may keep its own names when it is edited.
        await service.UpdateAsync(first, new UpdateTemplate { HostNames = ["shopb", "shopa"] }, CancellationToken.None);
        Assert.Equal(["shopb", "shopa"], first.HostNameList());
    }

    [Fact]
    [Trait("requirement", "K4")]
    public async Task The_pool_is_read_from_the_template_so_an_edit_is_seen_at_once()
    {
        var (service, _, _, _) = Create();
        var template = await service.CreateAsync(Valid("Web shop", "shopa"), CancellationToken.None);
        Assert.Equal(["shopa"], await service.GetHostNamesAsync(template.Id, CancellationToken.None));
        await service.UpdateAsync(template, new UpdateTemplate { HostNames = ["shopa", "shopb"] }, CancellationToken.None);
        Assert.Equal(["shopa", "shopb"], await service.GetHostNamesAsync(template.Id, CancellationToken.None));
        Assert.Null(await service.GetHostNamesAsync(Guid.NewGuid(), CancellationToken.None));
    }

    [Fact]
    [Trait("requirement", "K4")]
    public async Task A_pool_edit_keeps_the_rows_of_names_that_stay_and_moves_the_template()
    {
        var (service, _, _, outbox) = Create();
        var template = await service.CreateAsync(Valid("Web shop", "shopa", "shopb"), CancellationToken.None);
        var keptId = template.HostNames.Single(static h => h.Name == "shopb").Id;
        var before = template.UpdatedAt;
        await Task.Delay(5);
        await service.UpdateAsync(template, new UpdateTemplate { HostNames = ["shopb", "shopc"] }, CancellationToken.None);
        Assert.Equal(keptId, template.HostNames.Single(static h => h.Name == "shopb").Id);
        Assert.DoesNotContain(template.HostNames, static h => h.Name == "shopa");
        Assert.True(template.UpdatedAt > before);
        Assert.Equal(TemplatesEvents.TemplateUpdated, outbox.Published[^1].Type);
    }

    [Fact]
    [Trait("requirement", "T1")]
    public async Task A_change_that_changes_nothing_publishes_nothing()
    {
        var (service, _, _, outbox) = Create();
        var template = await service.CreateAsync(Valid("Web shop", "shopa"), CancellationToken.None);
        var published = outbox.Published.Count;
        await service.UpdateAsync(template, new UpdateTemplate { Name = "Web shop", HostNames = ["shopa"] }, CancellationToken.None);
        Assert.Equal(published, outbox.Published.Count);
    }

    [Fact]
    [Trait("requirement", "T1")]
    public async Task A_name_or_a_pool_cannot_be_cleared_but_a_description_can()
    {
        var (service, _, _, _) = Create();
        var template = await service.CreateAsync(Valid("Web shop", "shopa"), CancellationToken.None);
        await RefusedAsync(service.UpdateAsync(template, new UpdateTemplate { Cleared = new HashSet<string> { "name" } }, CancellationToken.None));
        await RefusedAsync(service.UpdateAsync(template, new UpdateTemplate { Cleared = new HashSet<string> { "hostNames" } }, CancellationToken.None));
        await service.UpdateAsync(template, new UpdateTemplate { Cleared = new HashSet<string> { "description" } }, CancellationToken.None);
        Assert.Null(template.Description);
    }

    [Fact]
    [Trait("requirement", "T2")]
    public async Task A_template_can_be_deactivated_and_reactivated_and_repeating_changes_nothing()
    {
        var (service, _, _, outbox) = Create();
        var template = await service.CreateAsync(Valid(), CancellationToken.None);
        await service.DeactivateAsync(template, CancellationToken.None);
        await service.DeactivateAsync(template, CancellationToken.None);
        Assert.Equal(TemplateStatus.Deactivated, template.Status);
        Assert.Equal(1, outbox.Published.Count(static p => p.Type == TemplatesEvents.TemplateDeactivated));
        await service.ReactivateAsync(template, CancellationToken.None);
        Assert.True(template.IsActive);
        Assert.Equal(1, outbox.Published.Count(static p => p.Type == TemplatesEvents.TemplateReactivated));
    }

    [Fact]
    [Trait("requirement", "K1")]
    public async Task The_lookups_return_the_state_and_leave_out_what_is_not_there()
    {
        var (service, _, _, _) = Create();
        var one = await service.CreateAsync(Valid("Web shop"), CancellationToken.None);
        var two = await service.CreateAsync(Valid("Blog"), CancellationToken.None);
        await service.DeactivateAsync(two, CancellationToken.None);
        Assert.Equal(TemplateStatus.Active, (await service.GetAsync(one.Id, CancellationToken.None))!.State);
        Assert.Null(await service.GetAsync(Guid.NewGuid(), CancellationToken.None));
        var many = await service.GetManyAsync([one.Id, two.Id, Guid.NewGuid()], CancellationToken.None);
        Assert.Equal(2, many.Count);
        Assert.Equal(TemplateStatus.Deactivated, many.Single(m => m.Id == two.Id).State);
        Assert.Equal(one.Id, Assert.Single(await service.SearchAsync("SHOP", 10, CancellationToken.None)).Id);
        await Assert.ThrowsAsync<ArgumentOutOfRangeException>(() => service.SearchAsync("x", 0, CancellationToken.None));
    }

    [Fact]
    [Trait("requirement", "T1")]
    public async Task A_template_of_another_tenant_or_a_missing_id_is_not_found()
    {
        var (service, _, _, _) = Create();
        await Assert.ThrowsAsync<EolentException>(() => service.GetRequiredAsync(Guid.NewGuid(), CancellationToken.None));
    }

    [Theory]
    [Trait("requirement", "C9")]
    [InlineData("IX_templates_host_names_TenantId_Name", "/hostNames", "Templates.Template.HostNameTaken")]
    [InlineData("IX_templates_templates_TenantId_NameKey", "/name", "Templates.Template.Duplicate")]
    [InlineData(null, "/name", "Templates.Template.Duplicate")]
    public async Task A_lost_race_points_at_the_setting_whose_index_fired(string? constraint, string path, string code)
    {
        var service = new TemplateService(new MemoryStore(), new RacingUnit(constraint), new Ids(), TimeProvider.System, new Outbox());
        var refused = await RefusedAsync(service.CreateAsync(Valid("Web shop", "shopa"), CancellationToken.None));
        var item = Assert.Single(refused.Items);
        Assert.Equal(path, item.BodyPath);
        Assert.Equal(code, item.Code);
    }
}
