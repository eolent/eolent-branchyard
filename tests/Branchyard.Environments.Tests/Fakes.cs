using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using Branchyard.Environments.Application;
using Branchyard.Environments.Application.Database;
using Branchyard.Environments.Application.Engine;
using Branchyard.Environments.Application.Rendering;
using Branchyard.Environments.Domain;
using Branchyard.Sources.Contracts;
using Branchyard.Templates.Contracts;
using Eolent.Kernel.Authorization;
using Eolent.Kernel.Events;
using Eolent.Kernel.Identifiers;
using Eolent.Kernel.Outbox;
using Eolent.Kernel.Persistence;
using Environment = Branchyard.Environments.Domain.Environment;

namespace Branchyard.Environments.Tests;

/// <summary>The store as lists in memory.</summary>
internal sealed class MemoryStore : IEnvironmentStore
{
    public List<Environment> Environments { get; } = [];

    public List<Deployment> Deployments { get; } = [];

    public Task<Environment?> GetAsync(Guid id, CancellationToken cancellationToken) => Task.FromResult(Environments.SingleOrDefault(r => r.Id == id));

    public Task<IReadOnlyList<Environment>> GetManyAsync(IReadOnlyCollection<Guid> ids, CancellationToken cancellationToken)
        => Task.FromResult<IReadOnlyList<Environment>>([.. Environments.Where(r => ids.Contains(r.Id))]);

    public Task<IReadOnlyList<Environment>> SearchAsync(string text, int limit, CancellationToken cancellationToken)
        => Task.FromResult<IReadOnlyList<Environment>>([.. Environments.Where(r => r.Name.Contains(text, StringComparison.OrdinalIgnoreCase)).Take(limit)]);

    public Task<EnvironmentPage> ListAsync(int limit, EnvironmentPosition? after, bool includeDestroyed, CancellationToken cancellationToken)
    {
        var rows = Environments.Where(r => includeDestroyed || r.IsLiving).OrderByDescending(static r => r.CreatedAt).ToList();
        return Task.FromResult(new EnvironmentPage([.. rows.Take(limit)], rows.Count > limit));
    }

    public Task<IReadOnlyList<Environment>> LivingAsync(CancellationToken cancellationToken) => Task.FromResult<IReadOnlyList<Environment>>([.. Environments.Where(static r => r.IsLiving)]);

    public Task<IReadOnlyList<Deployment>> DeploymentsAsync(Guid environmentId, CancellationToken cancellationToken)
        => Task.FromResult<IReadOnlyList<Deployment>>([.. Deployments.Where(d => d.EnvironmentId == environmentId).OrderByDescending(static d => d.Sequence)]);

    public Task<IReadOnlyList<Deployment>> WithLogTailFinishedBeforeAsync(DateTimeOffset cutoff, int limit, CancellationToken cancellationToken)
        => Task.FromResult<IReadOnlyList<Deployment>>([.. Deployments.Where(d => d.LogTail is not null && d.FinishedAt < cutoff).OrderBy(static d => d.FinishedAt).Take(limit)]);

    public Task<Deployment?> DeploymentAsync(Guid environmentId, Guid deploymentId, CancellationToken cancellationToken)
        => Task.FromResult(Deployments.SingleOrDefault(d => d.EnvironmentId == environmentId && d.Id == deploymentId));

    public Task<IReadOnlyList<Deployment>> UnfinishedAsync(CancellationToken cancellationToken)
        => Task.FromResult<IReadOnlyList<Deployment>>([.. Deployments.Where(static d => d.State is DeploymentStates.Queued or DeploymentStates.Building).OrderBy(static d => d.RequestedAt)]);

    public EngineReport? Report { get; set; }

    public Task<EngineReport?> EngineReportAsync(CancellationToken cancellationToken) => Task.FromResult(Report);

    public void Add(EngineReport entity) => Report = entity;

    public void Add(Environment entity) => Environments.Add(entity);

    public void Add(Deployment entity) => Deployments.Add(entity);
}

internal sealed class CountingUnit : IUnitOfWork
{
    public int Commits { get; private set; }

    public Task CommitAsync(CancellationToken cancellationToken)
    {
        Commits++;
        return Task.CompletedTask;
    }
}

internal sealed class Ids : IIdGenerator
{
    public Guid NewId() => Guid.CreateVersion7();
}

/// <summary>One template with the public example's pool and one published version.</summary>
internal sealed class Templates : ITemplateLookup, ITemplateVersionLookup
{
    public static readonly Guid TemplateId = Guid.Parse("10000000-0000-4000-8000-000000000001");

    public static readonly Guid VersionId = Guid.Parse("20000000-0000-4000-8000-000000000001");

    public string State { get; set; } = "active";

    public string VersionState { get; set; } = TemplateVersionStates.Published;

    public List<string> Pool { get; } = ["shopa", "shopb"];

    public VersionDefinition Definition { get; set; } = ComposeRendererTests.WebShop();

    private TemplateInfo Info => new(TemplateId, "web-shop", State);

    private TemplateVersionInfo Version => new(VersionId, TemplateId, 1, VersionState, "digest", Definition);

    Task<TemplateInfo?> ITemplateLookup.GetAsync(Guid id, CancellationToken cancellationToken) => Task.FromResult(id == TemplateId ? Info : null);

    public Task<IReadOnlyList<TemplateInfo>> GetManyAsync(IReadOnlyCollection<Guid> ids, CancellationToken cancellationToken)
        => Task.FromResult<IReadOnlyList<TemplateInfo>>(ids.Contains(TemplateId) ? [Info] : []);

    public Task<IReadOnlyList<TemplateInfo>> SearchAsync(string text, int limit, CancellationToken cancellationToken) => Task.FromResult<IReadOnlyList<TemplateInfo>>([Info]);

    public Task<IReadOnlyList<string>?> GetHostNamesAsync(Guid templateId, CancellationToken cancellationToken)
        => Task.FromResult<IReadOnlyList<string>?>(templateId == TemplateId ? Pool : null);

    Task<TemplateVersionInfo?> ITemplateVersionLookup.GetAsync(Guid versionId, CancellationToken cancellationToken) => Task.FromResult(versionId == VersionId ? Version : null);

    public Task<IReadOnlyList<TemplateVersionInfo>> ListPublishedAsync(Guid templateId, CancellationToken cancellationToken)
        => Task.FromResult<IReadOnlyList<TemplateVersionInfo>>(templateId == TemplateId && VersionState == TemplateVersionStates.Published ? [Version] : []);
}

/// <summary>The projects of the example, one open pull request of the web and one from a fork.</summary>
internal sealed class Sources : IProjectLookup, IPullRequestLookup, IBranchLookup
{
    public static readonly Guid OpenPullRequest = Guid.Parse("30000000-0000-4000-8000-000000000001");

    public static readonly Guid ForkPullRequest = Guid.Parse("30000000-0000-4000-8000-000000000002");

    public static Guid Project(int position) => Guid.Parse($"00000000-0000-4000-8000-00000000000{position + 1}");

    public string? HeadFailure { get; set; }

    private static readonly string[] Names = ["shop-migrator", "shop-api", "shop-web"];

    private static ProjectInfo Info(int i) => new(Project(i), Guid.Empty, "bitbucketServer", "ACME", Names[i], Names[i], $"https://git.example.test/scm/acme/{Names[i]}.git", "main", "active");

    private readonly PullRequestInfo[] _pullRequests =
    [
        new(OpenPullRequest, Project(2), "shop-web", "https://git.example.test/scm/acme/shop-web.git", "bitbucketServer", 42, "New cart", "feature/cart", "cccccccccccccccccccccccccccccccccccccccc", "open", false, "main", null),
        new(ForkPullRequest, Project(2), "shop-web", "https://git.example.test/scm/acme/shop-web.git", "bitbucketServer", 43, "From a fork", "fork/main", "dddddddddddddddddddddddddddddddddddddddd", "open", true, "main", null),
    ];

    /// <summary>The open pull request gets a new head commit (someone pushed).</summary>
    public void Move(string commit) => _pullRequests[0] = _pullRequests[0] with { HeadCommit = commit };

    /// <summary>The open pull request is merged, declined or the like.</summary>
    public void SetState(string state) => _pullRequests[0] = _pullRequests[0] with { State = state };

    Task<ProjectInfo?> IProjectLookup.GetAsync(Guid id, CancellationToken cancellationToken)
        => Task.FromResult(Enumerable.Range(0, 3).Select(Info).FirstOrDefault(p => p.Id == id));

    Task<IReadOnlyList<ProjectInfo>> IProjectLookup.GetManyAsync(IReadOnlyCollection<Guid> ids, CancellationToken cancellationToken)
        => Task.FromResult<IReadOnlyList<ProjectInfo>>([.. Enumerable.Range(0, 3).Select(Info).Where(p => ids.Contains(p.Id))]);

    Task<IReadOnlyList<ProjectInfo>> IProjectLookup.SearchAsync(string text, int limit, CancellationToken cancellationToken)
        => Task.FromResult<IReadOnlyList<ProjectInfo>>([.. Enumerable.Range(0, 3).Select(Info)]);

    public Task<ProjectResolution> ResolveByKeyAsync(string hostKey, string repoKey, string? sourceName, CancellationToken cancellationToken)
        => Task.FromResult(new ProjectResolution(ProjectResolutionOutcome.NotFound, null));

    Task<PullRequestInfo?> IPullRequestLookup.GetAsync(Guid id, CancellationToken cancellationToken) => Task.FromResult(_pullRequests.FirstOrDefault(p => p.Id == id));

    Task<IReadOnlyList<PullRequestInfo>> IPullRequestLookup.GetManyAsync(IReadOnlyCollection<Guid> ids, CancellationToken cancellationToken)
        => Task.FromResult<IReadOnlyList<PullRequestInfo>>([.. _pullRequests.Where(p => ids.Contains(p.Id))]);

    Task<IReadOnlyList<PullRequestInfo>> IPullRequestLookup.SearchAsync(Guid? projectId, string? state, string? text, int limit, CancellationToken cancellationToken)
        => Task.FromResult<IReadOnlyList<PullRequestInfo>>(_pullRequests);

    public Task<BranchHeadResult> GetHeadAsync(Guid projectId, string branch, CancellationToken cancellationToken)
        => Task.FromResult(HeadFailure is not null ? new BranchHeadResult(BranchLookupOutcome.HostFailed, null, HeadFailure)
            : branch == "missing" ? new BranchHeadResult(BranchLookupOutcome.BranchNotFound)
            : new BranchHeadResult(BranchLookupOutcome.Found, new string(branch == "main" ? 'a' : 'b', 40)));
}

internal sealed class Configuration : IEnvironmentsConfiguration
{
    public int Max { get; set; } = 1;

    public Task<int> GetMaxEnvironmentsAsync(CancellationToken cancellationToken) => Task.FromResult(Max);

    public int LogRetentionDays { get; set; } = 7;

    public string DataMount { get; set; } = "/";

    public Task<string> GetDataMountAsync(CancellationToken cancellationToken) => Task.FromResult(DataMount);

    public Task<int> GetLogRetentionDaysAsync(CancellationToken cancellationToken) => Task.FromResult(LogRetentionDays);

    public ExpirySettings Expiry { get; set; } = new(3, 10, 3);

    public Task<ExpirySettings> GetExpiryAsync(CancellationToken cancellationToken) => Task.FromResult(Expiry);

    public int MaxRunning { get; set; } = 10;

    public Task<int> GetMaxRunningAsync(CancellationToken cancellationToken) => Task.FromResult(MaxRunning);

    public Task<ProxySettings> GetProxyAsync(CancellationToken cancellationToken) => Task.FromResult(new ProxySettings("preview.example.test", "proxy", "websecure", ""));

    public Task<string> GetCloneRootAsync(CancellationToken cancellationToken) => Task.FromResult("/etc/komodo/repos");

    public DatabaseSettings? Database { get; set; } = new("sqlserver,1433", "branchyard-db");

    public Task<DatabaseSettings?> GetDatabaseAsync(CancellationToken cancellationToken) => Task.FromResult(Database);

    public Task<string> GetDatabaseCollationAsync(CancellationToken cancellationToken) => Task.FromResult("Czech_CI_AS");
}

/// <summary>The database server replaced by a record of what was asked of it (PRD D6).</summary>
internal sealed class RecordingDatabase : IEnvironmentDatabase
{
    public List<DatabaseSpec> Ensured { get; } = [];

    public List<(string Name, string Login)> Dropped { get; } = [];

    public DatabaseAdminException? Failure { get; set; }

    public List<string> Calls { get; } = [];

    public Task EnsureAsync(DatabaseSpec spec, CancellationToken cancellationToken)
    {
        Calls.Add("db.ensure");
        if (Failure is not null)
        {
            throw Failure;
        }

        Ensured.Add(spec);
        return Task.CompletedTask;
    }

    public Task DropAsync(string name, string login, CancellationToken cancellationToken)
    {
        Calls.Add("db.drop");
        if (Failure is not null)
        {
            throw Failure;
        }

        Dropped.Add((name, login));
        return Task.CompletedTask;
    }
}

/// <summary>Secrets "protected" as plain JSON: the tests check what is stored and redacted, not the encryption.</summary>
internal sealed class PlainSecrets : IEnvironmentSecrets
{
    public string Protect(Guid environmentId, IReadOnlyDictionary<string, string> values) => "protected:" + JsonSerializer.Serialize(values);

    public IReadOnlyDictionary<string, string>? Reveal(Guid environmentId, string protectedText)
        => JsonSerializer.Deserialize<Dictionary<string, string>>(protectedText["protected:".Length..]);
}

internal sealed class Callers : ICallerAccessor
{
    public static readonly Guid Owner = Guid.Parse("40000000-0000-4000-8000-000000000001");

    public static readonly Guid Other = Guid.Parse("40000000-0000-4000-8000-000000000002");

    public Caller? Current { get; set; } = new(PrincipalKind.User, Owner, null, null);
}

internal sealed class Permissions : IPermissionChecker
{
    public HashSet<string> Held { get; } = [];

    public Task<IReadOnlySet<string>> GetEffectivePermissionsAsync(Caller caller, CancellationToken cancellationToken) => Task.FromResult<IReadOnlySet<string>>(Held);

    public Task<bool> HasAsync(Caller caller, string permission, CancellationToken cancellationToken) => Task.FromResult(Held.Contains(permission));

    public Task RequireAsync(Caller caller, string permission, CancellationToken cancellationToken) => Task.CompletedTask;
}

/// <summary>An engine that records what it was asked and answers as told.</summary>
internal sealed class RecordingEngine : IEnvironmentEngine
{
    public List<EngineDeployment> Deployed { get; } = [];

    public List<(string Stack, IReadOnlyList<string> Clones)> Destroyed { get; } = [];

    public EngineOutcome Outcome { get; set; } = new(true, null, null, "update-1");

    public string State { get; set; } = ObservedStates.Running;

    /// <summary>Where the calls are noted in order, shared with the database fake, so a test can check what came first.</summary>
    public List<string>? Log { get; set; }

    /// <summary>Runs while a deployment is at the engine: a test uses it to ask for something in the middle of a build.</summary>
    public Func<Task>? DuringDeploy { get; set; }

    public async Task<EngineOutcome> DeployAsync(EngineDeployment deployment, CancellationToken cancellationToken)
    {
        Log?.Add("engine.deploy");
        if (DuringDeploy is not null)
        {
            await DuringDeploy().ConfigureAwait(false);
        }

        Deployed.Add(deployment);
        if (Outcome.Succeeded)
        {
            State = ObservedStates.Running;
        }

        return Outcome;
    }

    /// <summary>What the engine lists under Branchyard's names (PRD M1); set by a test.</summary>
    public EngineInventory Inventory { get; set; } = new([], []);

    public int Pruned { get; set; }

    public EngineException? PruneFailure { get; set; }

    public Task PruneAsync(CancellationToken cancellationToken)
    {
        if (PruneFailure is not null)
        {
            throw PruneFailure;
        }

        Pruned++;
        return Task.CompletedTask;
    }

    public List<EngineDisk> Disks { get; } = [new("/", 40, 100)];

    public EngineException? DisksFailure { get; set; }

    public Task<IReadOnlyList<EngineDisk>> DisksAsync(CancellationToken cancellationToken)
        => DisksFailure is not null ? throw DisksFailure : Task.FromResult<IReadOnlyList<EngineDisk>>([.. Disks]);

    public EngineException? ListFailure { get; set; }

    /// <summary>Runs after the listing is taken: a test uses it to change the records in the middle of a run.</summary>
    public Action? OnList { get; set; }

    public Task<EngineInventory> ListAsync(CancellationToken cancellationToken)
    {
        if (ListFailure is not null)
        {
            throw ListFailure;
        }

        var taken = Inventory;
        OnList?.Invoke();
        return Task.FromResult(taken);
    }

    public List<string> Stopped { get; } = [];

    public Exception? StopFailure { get; set; }

    public Task StopAsync(string stackName, CancellationToken cancellationToken)
    {
        Log?.Add("engine.stop");
        if (StopFailure is not null)
        {
            throw StopFailure;
        }

        Stopped.Add(stackName);
        State = ObservedStates.Stopped;
        return Task.CompletedTask;
    }

    public Task DestroyAsync(string stackName, IReadOnlyList<string> cloneNames, CancellationToken cancellationToken)
    {
        Log?.Add("engine.destroy");
        Destroyed.Add((stackName, cloneNames));
        return Task.CompletedTask;
    }

    public Task<string> GetStateAsync(string stackName, IReadOnlyList<string> oneTimeServices, CancellationToken cancellationToken) => Task.FromResult(State);
}

/// <summary>The service and the worker over the fakes.</summary>
internal sealed class World
{
    public MemoryStore Store { get; } = new();

    public CountingUnit Unit { get; } = new();

    public Templates Templates { get; } = new();

    public Sources Sources { get; } = new();

    public Configuration Configuration { get; } = new();

    public PlainSecrets Secrets { get; } = new();

    public Callers Callers { get; } = new();

    public Permissions Permissions { get; } = new();

    public RecordingEngine Engine { get; } = new();

    public RecordingDatabase Database { get; } = new();

    public ManualTime Time { get; } = new();

    public RecordingOutbox Outbox { get; } = new();

    public World() => Engine.Log = Database.Calls;

    public EnvironmentService Service => new(Store, Unit, new Ids(), Time, Templates, Templates, Sources, Sources, Sources, Configuration, Secrets, Callers, Permissions, Outbox);

    public EnvironmentMaintenance Maintenance => new(Store, Unit, Time, Configuration, Engine, new Ids(), Outbox);

    public EnvironmentWorker Worker => new(Store, Unit, Time, Engine, Configuration, Secrets, Database, Outbox, Service);
}

/// <summary>A clock a test moves: it starts on a Monday morning, so workdays are easy to count.</summary>
internal sealed class ManualTime : TimeProvider
{
    private DateTimeOffset _now = new(2026, 12, 14, 10, 0, 0, TimeSpan.Zero);

    public override DateTimeOffset GetUtcNow() => _now;

    public void Advance(TimeSpan span) => _now += span;

    public void Set(DateTimeOffset now) => _now = now;
}

/// <summary>An outbox that remembers what was published.</summary>
internal sealed class RecordingOutbox : IOutbox
{
    private readonly List<EventEnvelope> _pending = [];

    public List<(string Type, string Subject)> Published { get; } = [];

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
