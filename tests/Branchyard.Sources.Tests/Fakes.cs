using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using Branchyard.Sources.Application;
using Branchyard.Sources.Domain;
using Eolent.Kernel.Events;
using Eolent.Kernel.Identifiers;
using Eolent.Kernel.Outbox;
using Eolent.Kernel.Persistence;
using Eolent.Kernel.Settings;
using Microsoft.Extensions.Logging.Abstractions;

namespace Branchyard.Sources.Tests;

/// <summary>The stores, the unit of work and the rest that the use cases need, as lists in memory.</summary>
internal sealed class Fixture
{
    public static readonly DateTimeOffset Start = new(2026, 12, 11, 10, 0, 0, TimeSpan.Zero);

    public List<Source> Sources { get; } = [];

    public List<Project> Projects { get; } = [];

    public List<PullRequest> PullRequests { get; } = [];

    public FakeOutbox Outbox { get; } = new();

    public FakeUnit Unit { get; } = new();

    public FakeConfiguration Configuration { get; } = new();

    public FakeProtector Protector { get; } = new();

    public SourceService SourceService() => new(new SourceStore(Sources), Unit, new Ids(), new Clock(), new RecordSecret(Protector, NullLogger<RecordSecret>.Instance), Outbox, Configuration);

    public ProjectService ProjectService() => new(new ProjectStore(Projects), new SourceStore(Sources), Unit, new Ids(), new Clock(), Outbox, Configuration);

    public PullRequestService PullRequestService() => new(new PullRequestStore(PullRequests), new ProjectStore(Projects), new SourceStore(Sources));
}

internal sealed class Ids : IIdGenerator
{
    public Guid NewId() => Guid.CreateVersion7();
}

internal sealed class Clock : TimeProvider
{
    public override DateTimeOffset GetUtcNow() => Fixture.Start;
}

internal sealed class FakeUnit : IUnitOfWork
{
    public int Commits { get; private set; }

    public bool ThrowUniqueViolation { get; set; }

    public Task CommitAsync(CancellationToken cancellationToken)
    {
        if (ThrowUniqueViolation)
        {
            throw new UniqueViolationException();
        }

        Commits++;
        return Task.CompletedTask;
    }
}

internal sealed class FakeConfiguration : ISourcesConfiguration
{
    public SourceAddressRules Rules { get; set; } = new(false, ["forge.example.test"]);

    public Task<SourceAddressRules> GetAddressRulesAsync(CancellationToken cancellationToken) => Task.FromResult(Rules);
}

/// <summary>Protects a value as its purpose and the value, so a test can see which purpose was used and that the plain value is not what is stored.</summary>
internal sealed class FakeProtector : ISecretProtector
{
    public string Protect(string purpose, string value) => "protected[" + purpose + "]" + new string([.. value.Reverse()]);

    public bool TryUnprotect(string purpose, string protectedValue, out string value, out bool needsReencryption)
    {
        needsReencryption = false;
        var prefix = "protected[" + purpose + "]";
        if (protectedValue.StartsWith(prefix, StringComparison.Ordinal))
        {
            value = new string([.. protectedValue[prefix.Length..].Reverse()]);
            return true;
        }

        value = string.Empty;
        return false;
    }
}

internal sealed class FakeOutbox : IOutbox
{
    private readonly List<EventEnvelope> _pending = [];

    public IReadOnlyList<EventEnvelope> Pending => _pending;

    public void Add(EventEnvelope envelope) => _pending.Add(envelope);

    public EventEnvelope Publish<TData>(string type, TData data, string? subject = null)
        where TData : notnull
    {
        var envelope = new EventEnvelope
        {
            Id = Guid.NewGuid(),
            Source = "test",
            Type = type,
            Time = Fixture.Start,
            Subject = subject,
            Data = JsonSerializer.SerializeToElement(data, JsonSerializerOptions.Web),
            TraceParent = "00-00000000000000000000000000000000-0000000000000000-00",
            ActorType = ActorType.User,
        };
        _pending.Add(envelope);
        return envelope;
    }

    public void Clear() => _pending.Clear();
}

internal sealed class SourceStore(List<Source> rows) : ISourceStore
{
    public Task<Source?> GetAsync(Guid id, CancellationToken cancellationToken) => Task.FromResult(rows.FirstOrDefault(r => r.Id == id));

    public Task<IReadOnlyList<Source>> GetManyAsync(IReadOnlyCollection<Guid> ids, CancellationToken cancellationToken) => Task.FromResult<IReadOnlyList<Source>>([.. rows.Where(r => ids.Contains(r.Id))]);

    public Task<Source?> FindByNameKeyAsync(string nameKey, Guid? exceptId, CancellationToken cancellationToken) => Task.FromResult(rows.FirstOrDefault(r => r.NameKey == nameKey && r.Id != exceptId));

    public Task<Source?> FindByAddressKeyAsync(string kind, string baseUrlKey, Guid? exceptId, CancellationToken cancellationToken)
        => Task.FromResult(rows.FirstOrDefault(r => r.Kind == kind && r.BaseUrlKey == baseUrlKey && r.Id != exceptId));

    public Task<Page<Source>> ListAsync(int limit, ListPosition? after, CancellationToken cancellationToken) => Task.FromResult(new Page<Source>([.. rows.Take(limit)], rows.Count > limit));

    public Task<int> CountAsync(CancellationToken cancellationToken) => Task.FromResult(rows.Count);

    public void Add(Source source) => rows.Add(source);
}

internal sealed class ProjectStore(List<Project> rows) : IProjectStore
{
    public Task<Project?> GetAsync(Guid id, CancellationToken cancellationToken) => Task.FromResult(rows.FirstOrDefault(r => r.Id == id));

    public Task<IReadOnlyList<Project>> GetManyAsync(IReadOnlyCollection<Guid> ids, CancellationToken cancellationToken) => Task.FromResult<IReadOnlyList<Project>>([.. rows.Where(r => ids.Contains(r.Id))]);

    public Task<Project?> FindAsync(Guid sourceId, string hostKey, string repoKey, CancellationToken cancellationToken)
        => Task.FromResult(rows.FirstOrDefault(r => r.SourceId == sourceId && r.HostKey == hostKey && r.RepoKey == repoKey));

    public Task<IReadOnlyList<Project>> FindByKeysAsync(string hostKey, string repoKey, int limit, CancellationToken cancellationToken)
        => Task.FromResult<IReadOnlyList<Project>>([.. rows.Where(r => r.HostKey == hostKey && r.RepoKey == repoKey).Take(limit)]);

    public Task<IReadOnlyList<Project>> SearchAsync(string text, int limit, CancellationToken cancellationToken)
        => Task.FromResult<IReadOnlyList<Project>>([.. rows.Where(r => r.Name.Contains(text, StringComparison.OrdinalIgnoreCase)).Take(limit)]);

    public Task<Page<Project>> ListAsync(int limit, ListPosition? after, ProjectFilter filter, CancellationToken cancellationToken) => Task.FromResult(new Page<Project>([.. rows.Take(limit)], rows.Count > limit));

    public Task<int> CountAsync(ProjectFilter filter, CancellationToken cancellationToken) => Task.FromResult(rows.Count);

    public void Add(Project project) => rows.Add(project);
}

internal sealed class PullRequestStore(List<PullRequest> rows) : IPullRequestStore
{
    public FilterRecord? LastFilter { get; private set; }

    public Task<PullRequest?> GetAsync(Guid id, CancellationToken cancellationToken) => Task.FromResult(rows.FirstOrDefault(r => r.Id == id));

    public Task<IReadOnlyList<PullRequest>> GetManyAsync(IReadOnlyCollection<Guid> ids, CancellationToken cancellationToken) => Task.FromResult<IReadOnlyList<PullRequest>>([.. rows.Where(r => ids.Contains(r.Id))]);

    public Task<Page<PullRequest>> ListAsync(int limit, ListPosition? after, PullRequestFilter filter, CancellationToken cancellationToken)
    {
        LastFilter = new FilterRecord(filter);
        return Task.FromResult(new Page<PullRequest>([.. rows.Where(r => filter.States is null || filter.States.Count == 0 || filter.States.Contains(r.State)).Take(limit)], false));
    }

    public Task<int> CountAsync(PullRequestFilter filter, CancellationToken cancellationToken) => Task.FromResult(rows.Count);

    internal sealed record FilterRecord(PullRequestFilter Filter);
}
