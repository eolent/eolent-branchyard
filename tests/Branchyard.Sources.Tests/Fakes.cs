using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using Branchyard.Sources.Application;
using Branchyard.Sources.Domain;
using Eolent.Kernel.Errors;
using Eolent.Kernel.Events;
using Eolent.Kernel.Identifiers;
using Eolent.Kernel.Outbox;
using Eolent.Kernel.Persistence;
using Eolent.Kernel.Settings;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;

namespace Branchyard.Sources.Tests;

/// <summary>The stores, the unit of work and the rest that the use cases need, as lists in memory.</summary>
internal sealed class Fixture
{
    public static readonly DateTimeOffset Start = new(2026, 12, 11, 10, 0, 0, TimeSpan.Zero);

    public List<Source> Sources { get; } = [];

    public List<Project> Projects { get; } = [];

    public List<PullRequest> PullRequests { get; } = [];

    public Clock Time { get; } = new();

    public FakeOutbox Outbox { get; } = new();

    public FakeUnit Unit { get; } = new();

    public FakeConfiguration Configuration { get; } = new();

    public FakeProtector Protector { get; } = new();

    public SourceService SourceService() => new(new SourceStore(Sources), Unit, new Ids(), Time, new RecordSecret(Protector, NullLogger<RecordSecret>.Instance), Outbox, Configuration);

    public ProjectService ProjectService() => new(new ProjectStore(Projects), new SourceStore(Sources), Unit, new Ids(), Time, Outbox, Configuration);

    /// <summary>The poll over the same lists, with <paramref name="client"/> as the code host. Every step gets its own scope, as in the host.</summary>
    public PollService PollService(ICodeHostClient client, IUnitOfWork? unit = null)
    {
        var services = new ServiceCollection();
        services.AddSingleton<ISourceStore>(new SourceStore(Sources));
        services.AddSingleton<IProjectStore>(new ProjectStore(Projects));
        services.AddSingleton<IPullRequestStore>(new PullRequestStore(PullRequests));
        services.AddSingleton(client);
        services.AddSingleton(new RecordSecret(Protector, NullLogger<RecordSecret>.Instance));
        services.AddSingleton(unit ?? Unit);
        services.AddSingleton<IIdGenerator>(new Ids());
        services.AddSingleton<TimeProvider>(Time);
        services.AddSingleton<IOutbox>(Outbox);
        services.AddSingleton<ISourcesConfiguration>(Configuration);
        services.AddScoped<PollSteps>();
        services.AddScoped<PollService>();
        return services.BuildServiceProvider().GetRequiredService<PollService>();
    }

    public FakeAudit Audit { get; } = new();

    public CloneCredentialService CloneCredentialService() => new(new SourceStore(Sources), new ProjectStore(Projects), new RecordSecret(Protector, NullLogger<RecordSecret>.Instance), Audit, Unit, NullLogger<CloneCredentialService>.Instance);

    public PullRequestService PullRequestService() => new(new PullRequestStore(PullRequests), new ProjectStore(Projects), new SourceStore(Sources));
}

internal sealed class Ids : IIdGenerator
{
    public Guid NewId() => Guid.CreateVersion7();
}

internal sealed class Clock : TimeProvider
{
    public DateTimeOffset Now { get; set; } = Fixture.Start;

    public override DateTimeOffset GetUtcNow() => Now;
}

internal sealed class FakeUnit : IUnitOfWork
{
    public int Commits { get; private set; }

    public bool ThrowUniqueViolation { get; set; }

    /// <summary>The next commit loses a race against another writer, once.</summary>
    public bool ThrowConcurrencyOnce { get; set; }

    public Task CommitAsync(CancellationToken cancellationToken)
    {
        if (ThrowUniqueViolation)
        {
            throw new UniqueViolationException();
        }

        if (ThrowConcurrencyOnce)
        {
            ThrowConcurrencyOnce = false;
            throw new ConcurrencyConflictException("lost the race", new InvalidOperationException());
        }

        Commits++;
        return Task.CompletedTask;
    }
}

internal sealed class FakeConfiguration : ISourcesConfiguration
{
    public SourceAddressRules Rules { get; set; } = new(false, ["forge.example.test"]);

    public int MaxRequests { get; set; } = 200;

    public Task<SourceAddressRules> GetAddressRulesAsync(CancellationToken cancellationToken) => Task.FromResult(Rules);

    public Task<int> GetMaxRequestsPerPollAsync(CancellationToken cancellationToken) => Task.FromResult(MaxRequests);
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

    public Task<IReadOnlyList<Guid>> ListPollableIdsAsync(CancellationToken cancellationToken)
        => Task.FromResult<IReadOnlyList<Guid>>([.. rows.Where(r => r.IsPollable).OrderBy(r => r.LastPolledAt ?? DateTimeOffset.MinValue).Select(r => r.Id)]);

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

    public Task<IReadOnlyList<Guid>> ListFollowedIdsAsync(Guid sourceId, CancellationToken cancellationToken)
        => Task.FromResult<IReadOnlyList<Guid>>([.. rows.Where(r => r.SourceId == sourceId && r.IsFollowed && r.IsActive).OrderBy(r => r.LastPolledAt ?? DateTimeOffset.MinValue).Select(r => r.Id)]);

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

    public Task<IReadOnlyList<PullRequest>> ListOpenTrackedAsync(Guid projectId, CancellationToken cancellationToken)
        => Task.FromResult<IReadOnlyList<PullRequest>>([.. rows.Where(r => r.ProjectId == projectId && r.State == PullRequestState.Open)]);

    public Task<IReadOnlyList<PullRequest>> FindTrackedByNumbersAsync(Guid projectId, IReadOnlyCollection<int> numbers, CancellationToken cancellationToken)
        => Task.FromResult<IReadOnlyList<PullRequest>>([.. rows.Where(r => r.ProjectId == projectId && numbers.Contains(r.Number))]);

    public void Add(PullRequest pullRequest) => rows.Add(pullRequest);

    internal sealed record FilterRecord(PullRequestFilter Filter);
}

internal sealed class FakeAudit : Eolent.Kernel.Audit.IAuditTrail
{
    public List<(string Module, string Entity, string? ResourceId, string Action)> Actions { get; } = [];

    public void RecordAction(string moduleName, string entity, string? resourceId, string action) => Actions.Add((moduleName, entity, resourceId, action));

    public void RecordUpdate(string moduleName, string entity, string? resourceId, IReadOnlyList<Eolent.Kernel.Audit.AuditChange> changes)
    {
    }
}
