using System;
using Eolent.Kernel.Audit;
using Eolent.Kernel.Domain;
using Eolent.Kernel.Tenants;

namespace Branchyard.Environments.Domain;

/// <summary>What the record wants of an environment (PRD section 5): running, stopped or destroyed. A stopped environment keeps its data; a destroyed one is removed, and its record stays for history.</summary>
public static class WantedStates
{
    /// <summary>It should run.</summary>
    public const string Running = "running";

    /// <summary>It should be stopped: its data stays, its containers do not run (PRD E6).</summary>
    public const string Stopped = "stopped";

    /// <summary>It should be removed; the removal is finished when <see cref="Environment.DestroyedAt"/> is set (PRD E6).</summary>
    public const string Destroyed = "destroyed";
}

/// <summary>What Branchyard last saw at the engine (PRD section 5); set from the engine's answers, never by a person.</summary>
public static class ObservedStates
{
    /// <summary>Not asked yet, or the engine's answer could not be read.</summary>
    public const string Unknown = "unknown";

    /// <summary>The first deployment runs.</summary>
    public const string Creating = "creating";

    /// <summary>All its containers run.</summary>
    public const string Running = "running";

    /// <summary>Some run, some do not.</summary>
    public const string Degraded = "degraded";

    /// <summary>Its containers are stopped.</summary>
    public const string Stopped = "stopped";

    /// <summary>The last deployment failed.</summary>
    public const string Failed = "failed";

    /// <summary>Removed from the engine.</summary>
    public const string Destroyed = "destroyed";
}

/// <summary>The comparison key of a name (ERD section 2): computed by the application and stored.</summary>
public static class ComparisonKey
{
    /// <summary>The key of <paramref name="text"/>: trimmed and lower case (PRD E2).</summary>
    public static string Of(string text)
    {
        ArgumentNullException.ThrowIfNull(text);
        return text.Trim().ToLowerInvariant();
    }
}

/// <summary>
/// A running copy of one published template version (PRD section 3, ERD "Environment"). This first build keeps the slots in the deployments (each deployment records the ref and commit of every built component);
/// the environment's current slots are those of its last deployment.
/// </summary>
public sealed class Environment : ITenantScoped, IVersioned
{
    /// <summary>The identifier, a UUIDv7 from <c>IIdGenerator</c>.</summary>
    public Guid Id { get; set; }

    /// <summary>The tenant the row belongs to; the data layer stamps it and never lets it change.</summary>
    public Guid TenantId { get; set; }

    /// <summary>The name the person chose (PRD E1).</summary>
    public string Name { get; set; } = string.Empty;

    /// <summary>The comparison key of <see cref="Name"/> (PRD E2).</summary>
    public string NameKey { get; set; } = string.Empty;

    /// <summary>The host name from the template's pool; it decides the addresses (PRD E2, E7).</summary>
    public string HostName { get; set; } = string.Empty;

    /// <summary>The <c>templates</c> template. No foreign key (ADR 0009).</summary>
    public Guid TemplateId { get; set; }

    /// <summary>The <c>templates</c> version it runs. No foreign key.</summary>
    public Guid TemplateVersionId { get; set; }

    /// <summary>Snapshot of the template's name.</summary>
    public string TemplateName { get; set; } = string.Empty;

    /// <summary>Snapshot of the version's number.</summary>
    public int TemplateVersionNumber { get; set; }

    /// <summary>The principal id of the person who created it (PRD E3).</summary>
    public string OwnerSubject { get; set; } = string.Empty;

    /// <summary>See <see cref="WantedStates"/>.</summary>
    public string WantedState { get; set; } = WantedStates.Running;

    /// <summary>See <see cref="ObservedStates"/>.</summary>
    public string ObservedState { get; set; } = ObservedStates.Unknown;

    /// <summary>When the engine last answered.</summary>
    [AuditIgnore]
    public DateTimeOffset? ObservedAt { get; set; }

    /// <summary>A difference between the record and the engine, shown to the user; secret values are replaced by their names before it is stored (PRD D5).</summary>
    [AuditIgnore]
    public string? ObservationNote { get; set; }

    /// <summary>The followed pull requests that are no longer open, as <c>component: state</c> (PRD L4); null when there are none.</summary>
    public string? FollowNotice { get; set; }

    /// <summary>The normalised definition of the version (JSON), copied when the environment is created, so rendering never needs the version again (PRD open question 3).</summary>
    [AuditIgnore]
    public string DefinitionSnapshot { get; set; } = string.Empty;

    /// <summary>SHA-256 of <see cref="DefinitionSnapshot"/>.</summary>
    public string DefinitionDigest { get; set; } = string.Empty;

    /// <summary>The engine's name for the environment's running files (its stack).</summary>
    public string EngineStackName { get; set; } = string.Empty;

    /// <summary>
    /// The generated secrets of the environment (PRD D5) as one protected JSON object, name to value, written with the platform's secret mechanism (ADR 0026) and never returned by the API.
    /// Null when the template uses none, and cleared when the environment is destroyed.
    /// </summary>
    public string? ProtectedSecret { get; set; }

    /// <summary>The environment's database (PRD D6), resolved when it was created; null when the template has none.</summary>
    public string? DatabaseName { get; set; }

    /// <summary>The name of the environment's own login at the database server: an identifier, not a secret. Its password is one of the generated secrets (PRD D5).</summary>
    public string? DatabaseLogin { get; set; }

    /// <summary>When a running environment is stopped by the worker (PRD E5): a moment the owner always sees. Extending moves it.</summary>
    public DateTimeOffset ExpiresAt { get; set; }

    /// <summary>The expiry for which the <c>expiring</c> event was published (PRD section 7): one notice per expiry; an extension moves <see cref="ExpiresAt"/> and so allows the next one.</summary>
    public DateTimeOffset? ExpiringNoticeFor { get; set; }

    /// <summary>When it was set to keep running (PRD E9); null for an environment that expires. While it is set, <see cref="ExpiresAt"/> means nothing and the worker neither stops nor destroys the environment for its age.</summary>
    public DateTimeOffset? KeptAt { get; set; }

    /// <summary>The principal id of the person who set it to keep running.</summary>
    public string? KeptBy { get; set; }

    /// <summary>Why it is kept, as that person wrote it.</summary>
    public string? KeptReason { get; set; }

    /// <summary>When it last stopped being kept (PRD E9): a stopped environment's grace period counts from here when this is later than its stop, so letting go never destroys it at once.</summary>
    public DateTimeOffset? ReleasedAt { get; set; }

    /// <summary>When it was last stopped (PRD E5, E6); null while it is wanted running.</summary>
    public DateTimeOffset? StoppedAt { get; set; }

    /// <summary>Set when the removal is finished (PRD E6); the name and the host name are held until then.</summary>
    public DateTimeOffset? DestroyedAt { get; set; }

    /// <summary>When the row was created.</summary>
    public DateTimeOffset CreatedAt { get; set; }

    /// <summary>The concurrency token; the data layer sets it on every change.</summary>
    [AuditIgnore]
    public string Version { get; set; } = string.Empty;

    /// <summary>Bookkeeping that changes with every change.</summary>
    [AuditIgnore]
    public DateTimeOffset UpdatedAt { get; set; }

    /// <summary>Whether the environment still holds its name and host name (PRD E2, E6).</summary>
    public bool IsLiving => DestroyedAt is null;

    /// <summary>Whether it is kept without an expiry (PRD E9).</summary>
    public bool IsKept => KeptAt is not null;

    /// <summary>When a stopped environment is destroyed (PRD E5): the grace period in workdays after its last stop, or after it stopped being kept when that is later (PRD E9); null unless it is wanted stopped, and for one that is kept.</summary>
    public DateTimeOffset? DestroyAtOf(int graceWorkdays)
        => !IsKept && WantedState == WantedStates.Stopped && StoppedAt is { } stopped ? Workdays.Add(ReleasedAt is { } released && released > stopped ? released : stopped, graceWorkdays) : null;

    /// <summary>
    /// Whether the environment holds a place of the running limit (ERD section 5, the one definition): it is wanted running, or it is wanted stopped or destroyed and the engine has not yet confirmed it,
    /// because its containers may still run. The observed state can only keep a place a moment longer, never grant one.
    /// </summary>
    public bool HoldsPlace => IsLiving && (WantedState == WantedStates.Running || ObservedState is not (ObservedStates.Stopped or ObservedStates.Destroyed));
}

/// <summary>The reasons of a deployment (ERD Deployment.reason) that this build uses.</summary>
public static class DeploymentReasons
{
    /// <summary>The first deployment of a new environment.</summary>
    public const string Create = "create";

    /// <summary>A deployment asked for again, with the same or other refs.</summary>
    public const string Redeploy = "redeploy";

    /// <summary>The deployment that brings a stopped environment back (PRD E6).</summary>
    public const string Start = "start";

    /// <summary>A deployment the system requested because a followed pull request moved (PRD L4).</summary>
    public const string Follow = "follow";
}

/// <summary>What a queued deployment waits for (ERD Deployment.waitingFor). A queued deployment that waits for nothing is granted and runs at the worker's next step.</summary>
public static class DeploymentWaits
{
    /// <summary>A place among the running environments (PRD D7): a create or a start waits for one, and is never replaced while it waits (D1).</summary>
    public const string Capacity = "capacity";
}

/// <summary>The states of a deployment (PRD section 5).</summary>
public static class DeploymentStates
{
    /// <summary>Waiting for the worker.</summary>
    public const string Queued = "queued";

    /// <summary>Clones and builds at the engine.</summary>
    public const string Building = "building";

    /// <summary>Done.</summary>
    public const string Succeeded = "succeeded";

    /// <summary>The rendering, the clone, the build or the start failed; <see cref="Deployment.FailureSummary"/> says why.</summary>
    public const string Failed = "failed";

    /// <summary>Not run, because the environment was destroyed first.</summary>
    public const string Cancelled = "cancelled";
}

/// <summary>One attempt to bring an environment to its wanted state (PRD D2, ERD "Deployment").</summary>
public sealed class Deployment : ITenantScoped, IVersioned
{
    /// <summary>The identifier.</summary>
    public Guid Id { get; set; }

    /// <summary>The tenant; the data layer stamps it.</summary>
    public Guid TenantId { get; set; }

    /// <summary>The environment.</summary>
    public Guid EnvironmentId { get; set; }

    /// <summary>1, 2, ... per environment.</summary>
    public int Sequence { get; set; }

    /// <summary>See <see cref="DeploymentReasons"/>.</summary>
    public string Reason { get; set; } = DeploymentReasons.Create;

    /// <summary>The principal id of the person who asked for it.</summary>
    public string? RequestedBySubject { get; set; }

    /// <summary>See <see cref="DeploymentStates"/>.</summary>
    public string State { get; set; } = DeploymentStates.Queued;

    /// <summary>While queued: <see cref="DeploymentWaits.Capacity"/> until the worker grants a place; null when it waits for nothing and once it has left the queue (PRD D7).</summary>
    public string? WaitingFor { get; set; }

    /// <summary>When it was asked for; the queue is ordered by it.</summary>
    public DateTimeOffset RequestedAt { get; set; }

    /// <summary>When the worker started it.</summary>
    public DateTimeOffset? StartedAt { get; set; }

    /// <summary>When it ended.</summary>
    public DateTimeOffset? FinishedAt { get; set; }

    /// <summary>A stable code of the failure.</summary>
    public string? FailureCode { get; set; }

    /// <summary>The engine's error text, secret values replaced by their names (PRD D5).</summary>
    public string? FailureSummary { get; set; }

    /// <summary>The end of the engine's log of this deployment, with every secret value replaced by its name before it was stored (PRD D2, D5); null until it finished, and after <see cref="LogTailClearedAt"/>.</summary>
    public string? LogTail { get; set; }

    /// <summary>When the maintenance job cleared <see cref="LogTail"/> (PRD M3).</summary>
    public DateTimeOffset? LogTailClearedAt { get; set; }

    /// <summary>The engine's record of the run.</summary>
    public string? EngineUpdateId { get; set; }

    /// <summary>The chosen ref and the resolved commit of every built component (JSON; the ERD's DeploymentSlot rows, kept as one column in this build).</summary>
    public string SlotsJson { get; set; } = "[]";

    /// <summary>The rendering, secrets as placeholders (PRD D5).</summary>
    [AuditIgnore]
    public string? ComposeText { get; set; }

    /// <summary>SHA-256 of <see cref="ComposeText"/>.</summary>
    public string? ComposeDigest { get; set; }

    /// <summary>When the row was created.</summary>
    public DateTimeOffset CreatedAt { get; set; }

    /// <summary>The concurrency token.</summary>
    [AuditIgnore]
    public string Version { get; set; } = string.Empty;

    /// <summary>Bookkeeping.</summary>
    [AuditIgnore]
    public DateTimeOffset UpdatedAt { get; set; }
}

/// <summary>The last comparison of what the engine has under Branchyard's names with what Branchyard records (PRD M1, ERD "EngineReport"): one row per tenant, replaced by each run. It only reports; nothing is deleted.</summary>
public sealed class EngineReport : ITenantScoped, IVersioned
{
    /// <summary>The identifier.</summary>
    public Guid Id { get; set; }

    /// <summary>The tenant; the data layer stamps it.</summary>
    public Guid TenantId { get; set; }

    /// <summary>When the comparison ran; null while only the cleaning (M2) has run.</summary>
    public DateTimeOffset? RanAt { get; set; }

    /// <summary>When the engine last pruned its unused images and build cache (PRD M2); null if it never succeeded.</summary>
    public DateTimeOffset? PrunedAt { get; set; }

    /// <summary>Why the last prune failed; null when it succeeded.</summary>
    public string? PruneError { get; set; }

    /// <summary>The mount point of the data disk that was measured (PRD M2).</summary>
    public string? DiskMount { get; set; }

    /// <summary>Its used part in GB.</summary>
    public double? DiskUsedGb { get; set; }

    /// <summary>Its size in GB.</summary>
    public double? DiskTotalGb { get; set; }

    /// <summary>Why the disk could not be measured; null when it was.</summary>
    public string? DiskError { get; set; }

    /// <summary>The share of the disk in use, 0 to 100; null when it was not measured.</summary>
    public double? DiskPercent => DiskTotalGb is > 0 && DiskUsedGb is { } used ? used / DiskTotalGb * 100 : null;

    /// <summary>Whether the data disk is over <see cref="DiskWarningPercent"/> full (PRD M2).</summary>
    public bool DiskWarning => DiskPercent > DiskWarningPercent;

    /// <summary>The share of the data disk that raises the warning.</summary>
    public const double DiskWarningPercent = 80;

    /// <summary>Why the engine could not be read, when it could not (the lists are then empty); null when it was read.</summary>
    public string? EngineError { get; set; }

    /// <summary>JSON: what the engine has under Branchyard's names and Branchyard has no record of (<c>kind</c>, <c>name</c>).</summary>
    public string OnlyInEngineJson { get; set; } = "[]";

    /// <summary>JSON: what Branchyard records and the engine lacks (<c>kind</c>, <c>name</c>, <c>environmentId</c>).</summary>
    public string OnlyInRecordsJson { get; set; } = "[]";

    /// <summary>When the row was created.</summary>
    public DateTimeOffset CreatedAt { get; set; }

    /// <summary>The concurrency token.</summary>
    [AuditIgnore]
    public string Version { get; set; } = string.Empty;

    /// <summary>Bookkeeping.</summary>
    [AuditIgnore]
    public DateTimeOffset UpdatedAt { get; set; }
}
