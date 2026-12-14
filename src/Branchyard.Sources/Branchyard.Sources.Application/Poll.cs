using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Branchyard.Sources.Domain;
using Eolent.Kernel.Errors;
using Eolent.Kernel.Identifiers;
using Eolent.Kernel.Outbox;
using Eolent.Kernel.Persistence;
using Eolent.Kernel.Settings;

namespace Branchyard.Sources.Application;

/// <summary>The requests one poll may still make to one source (PRD H7). Every call to the host takes one first.</summary>
public sealed class RequestBudget
{
    private readonly int _limit;
    private int _used;

    /// <summary>Creates a budget of <paramref name="limit"/> requests.</summary>
    public RequestBudget(int limit) => _limit = limit;

    /// <summary>Requests made so far.</summary>
    public int Used => _used;

    /// <summary>Takes one request; false when the budget is used up.</summary>
    public bool TryTake()
    {
        if (_used >= _limit)
        {
            return false;
        }

        _used++;
        return true;
    }
}

/// <summary>How the poll of one project ended.</summary>
public enum ProjectPollStatus
{
    /// <summary>Read and applied.</summary>
    Ok,

    /// <summary>The host or the answer failed; see <see cref="ProjectPollOutcome.Failure"/>.</summary>
    Failed,

    /// <summary>Another run changed the same rows first; nothing was applied and the next poll does it (ERD section 4).</summary>
    Skipped,

    /// <summary>The request limit of the poll was reached before the project could be read completely; nothing was applied (PRD H7).</summary>
    OutOfBudget,
}

/// <summary>The result of the poll of one project.</summary>
/// <param name="Status">How it ended.</param>
/// <param name="Failure">One of <see cref="CodeHostFailures"/> when <paramref name="Status"/> is <see cref="ProjectPollStatus.Failed"/>.</param>
/// <param name="Created">Pull requests seen for the first time.</param>
/// <param name="Updated">Pull requests whose title, branches, head commit or state changed.</param>
/// <param name="Closed">Pull requests that stopped being open.</param>
public sealed record ProjectPollOutcome(ProjectPollStatus Status, string? Failure = null, int Created = 0, int Updated = 0, int Closed = 0);

/// <summary>The result of the poll of one source.</summary>
/// <param name="SourceId">The source.</param>
/// <param name="ProjectsPolled">Projects read and applied.</param>
/// <param name="ProjectsFailed">Projects that failed.</param>
/// <param name="ProjectsSkipped">Projects left to the next poll because another run got there first.</param>
/// <param name="ProjectsLeft">Projects not reached because the poll stopped (the request limit, or a failure of the whole source).</param>
/// <param name="Failure">The failure that was recorded on the source, or null.</param>
/// <param name="Created">Pull requests seen for the first time.</param>
/// <param name="Updated">Pull requests changed.</param>
/// <param name="Closed">Pull requests that stopped being open.</param>
public sealed record SourcePollResult(Guid SourceId, int ProjectsPolled, int ProjectsFailed, int ProjectsSkipped, int ProjectsLeft, string? Failure, int Created, int Updated, int Closed);

/// <summary>The text of a recorded poll failure: the stable name and a short sentence built from it, never the host's text (PRD S5, H5).</summary>
public static class PollErrors
{
    /// <summary>The text stored in <c>lastPollError</c> for <paramref name="failure"/>.</summary>
    public static string Text(string failure) => failure switch
    {
        CodeHostFailures.Unreachable => "unreachable: the code host does not answer",
        CodeHostFailures.Refused => "refused: the code host refused the request",
        CodeHostFailures.Unauthorised => "unauthorised: the credential was not accepted",
        CodeHostFailures.NotFound => "notFound: the repository was not found",
        CodeHostFailures.RateLimited => "rateLimited: the code host asked to slow down",
        CodeHostFailures.UnsupportedAnswer => "unsupportedAnswer: the answer of the code host cannot be read",
        _ => "failed: the call to the code host failed",
    };

    /// <summary>
    /// The text recorded on a project that alone needs more requests than the limit of a poll (PRD H7). It is recorded so that the project goes to the back of the order and the others are reached; without it the
    /// same project would be first, and run out of requests, in every poll.
    /// </summary>
    public const string OverBudget = "failed: the project needs more requests than one poll may make (Sources.MaxRequestsPerPoll)";

    /// <summary>Whether the failure concerns the whole source (so the poll stops asking it) and not one repository.</summary>
    public static bool IsSourceWide(string failure) => failure is CodeHostFailures.Unreachable or CodeHostFailures.Unauthorised or CodeHostFailures.Refused or CodeHostFailures.RateLimited;
}

/// <summary>
/// The steps of a poll, each meant to run in a scope of its own so that its unit of work is its own: a project that fails or loses a race does not take the others with it, and its failure is written in a
/// transaction of its own (PRD R4, ERD section 4). <see cref="PollService"/> drives them.
/// </summary>
public sealed class PollSteps
{
    /// <summary>The least time between two polls of one source when a person asks (PRD R7).</summary>
    public static readonly TimeSpan RefreshGap = TimeSpan.FromSeconds(10);

    private readonly ISourceStore _sources;
    private readonly IProjectStore _projects;
    private readonly IPullRequestStore _pullRequests;
    private readonly ICodeHostClient _client;
    private readonly RecordSecret _secrets;
    private readonly IUnitOfWork _unit;
    private readonly IIdGenerator _ids;
    private readonly TimeProvider _time;
    private readonly IOutbox _outbox;
    private readonly ISourcesConfiguration _configuration;

    /// <summary>Creates the steps.</summary>
    public PollSteps(ISourceStore sources, IProjectStore projects, IPullRequestStore pullRequests, ICodeHostClient client, RecordSecret secrets, IUnitOfWork unit, IIdGenerator ids, TimeProvider time, IOutbox outbox, ISourcesConfiguration configuration)
    {
        ArgumentNullException.ThrowIfNull(sources);
        ArgumentNullException.ThrowIfNull(projects);
        ArgumentNullException.ThrowIfNull(pullRequests);
        ArgumentNullException.ThrowIfNull(client);
        ArgumentNullException.ThrowIfNull(secrets);
        ArgumentNullException.ThrowIfNull(unit);
        ArgumentNullException.ThrowIfNull(ids);
        ArgumentNullException.ThrowIfNull(time);
        ArgumentNullException.ThrowIfNull(outbox);
        ArgumentNullException.ThrowIfNull(configuration);
        (_sources, _projects, _pullRequests, _client, _secrets, _unit, _ids, _time, _outbox, _configuration) = (sources, projects, pullRequests, client, secrets, unit, ids, time, outbox, configuration);
    }

    /// <summary>The ids of the sources the schedule polls, the one polled least recently first.</summary>
    public Task<IReadOnlyList<Guid>> PollableSourcesAsync(CancellationToken cancellationToken) => _sources.ListPollableIdsAsync(cancellationToken);

    /// <summary>What a poll of a source starts with.</summary>
    /// <param name="Connection">The connection for the calls, or null when the credential could not be read.</param>
    /// <param name="ProjectIds">The projects to poll, the one polled least recently first.</param>
    /// <param name="Budget">The request limit of this poll.</param>
    public sealed record Start(CodeHostConnection? Connection, IReadOnlyList<Guid> ProjectIds, RequestBudget Budget);

    /// <summary>
    /// Marks the start of the poll of a source (PRD R7: the ten seconds count from here) and prepares it. A source that cannot be polled (not active, no credential) answers null. With <paramref name="throttle"/>, a
    /// source polled less than ten seconds ago is refused with <c>429 Sources.Refresh.TooSoon</c>. With <paramref name="onlyProject"/> only that project is polled.
    /// </summary>
    public async Task<Start?> BeginAsync(Guid sourceId, bool throttle, Guid? onlyProject, CancellationToken cancellationToken)
    {
        var source = await _sources.GetAsync(sourceId, cancellationToken).ConfigureAwait(false);
        if (source is null || !source.IsPollable)
        {
            return null;
        }

        var now = _time.GetUtcNow();
        if (throttle && source.LastPolledAt is { } last && now - last < RefreshGap)
        {
            throw TooSoon();
        }

        source.StartPoll(now);
        try
        {
            await _unit.CommitAsync(cancellationToken).ConfigureAwait(false);
        }
        catch (Exception exception) when (exception is ConcurrencyConflictException or UniqueViolationException)
        {
            // Another poll of this source started between the read and the save. A person's refresh gets the answer of a refresh that came too soon; the schedule skips the source for this run.
            return throttle ? throw TooSoon() : null;
        }

        var limit = await _configuration.GetMaxRequestsPerPollAsync(cancellationToken).ConfigureAwait(false);
        var password = _secrets.Reveal(SourceSecrets.Password, source.Id, source.Password!);
        var connection = password is null ? null : new CodeHostConnection(source.BaseUrl, source.AuthScheme, source.Username, password);
        var ids = onlyProject is { } one ? [one] : await _projects.ListFollowedIdsAsync(sourceId, cancellationToken).ConfigureAwait(false);
        return new Start(connection, ids, new RequestBudget(limit));
    }

    /// <summary>
    /// Writes the result of the poll of a source (PRD S5): the stable name of the first failure, or success. A success is written only when <paramref name="wholeSource"/> says every followed project was
    /// asked: a refresh of one project leaves the health of the source as it was, because it checked no more than that project.
    /// </summary>
    public async Task FinishAsync(Guid sourceId, string? failure, bool wholeSource, CancellationToken cancellationToken)
    {
        var source = await _sources.GetAsync(sourceId, cancellationToken).ConfigureAwait(false);
        if (source is null)
        {
            return;
        }

        if (failure is null)
        {
            if (!wholeSource)
            {
                return;
            }

            source.RecordPollSuccess();
        }
        else
        {
            source.RecordPollFailure(PollErrors.Text(failure));
        }

        source.UpdatedAt = _time.GetUtcNow();
        await _unit.CommitAsync(cancellationToken).ConfigureAwait(false);
    }

    /// <summary>Writes the failure of a project, <paramref name="error"/> being the text of <see cref="PollErrors"/>, in a transaction of its own (PRD R4).</summary>
    public async Task RecordProjectFailureAsync(Guid projectId, string error, CancellationToken cancellationToken)
    {
        var project = await _projects.GetAsync(projectId, cancellationToken).ConfigureAwait(false);
        if (project is null)
        {
            return;
        }

        var now = _time.GetUtcNow();
        project.RecordPollFailure(now, error);
        project.UpdatedAt = now;
        await _unit.CommitAsync(cancellationToken).ConfigureAwait(false);
    }

    /// <summary>
    /// Polls one project: reads the host first, outside any write, then applies everything in one short transaction (ERD section 4). A failure of the host, an answer that cannot be read and the limit of requests
    /// end the poll of this project without a change; a lost race leaves it to the next poll.
    /// </summary>
    public async Task<ProjectPollOutcome> PollProjectAsync(Guid projectId, CodeHostConnection connection, RequestBudget budget, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(connection);
        ArgumentNullException.ThrowIfNull(budget);
        var project = await _projects.GetAsync(projectId, cancellationToken).ConfigureAwait(false);
        if (project is null || !project.IsActive)
        {
            return new ProjectPollOutcome(ProjectPollStatus.Skipped);
        }

        HostRepository repository;
        string? defaultBranch;
        var listed = new Dictionary<int, HostPullRequest>();
        var reported = new Dictionary<int, HostPullRequest?>();
        IReadOnlyList<PullRequest> open;
        try
        {
            repository = await _client.GetRepositoryAsync(connection, project.HostKey, project.RepoKey, Allow(budget, cancellationToken)).ConfigureAwait(false);
            defaultBranch = await _client.GetDefaultBranchAsync(connection, project.HostKey, project.RepoKey, Allow(budget, cancellationToken)).ConfigureAwait(false);
            int? start = 0;
            while (start is { } from)
            {
                var page = await _client.ListOpenPullRequestsAsync(connection, project.HostKey, project.RepoKey, from, Allow(budget, cancellationToken)).ConfigureAwait(false);
                foreach (var item in page.Items)
                {
                    listed[item.Observed.Number] = item;
                }

                start = page.NextStart;
            }

            // The rows that are open here and were not listed: ask the host what became of each, one by one (PRD R2).
            open = await _pullRequests.ListOpenTrackedAsync(project.Id, cancellationToken).ConfigureAwait(false);
            foreach (var row in open.Where(r => !listed.ContainsKey(r.Number)))
            {
                try
                {
                    reported[row.Number] = await _client.GetPullRequestAsync(connection, project.HostKey, project.RepoKey, row.Number, Allow(budget, cancellationToken)).ConfigureAwait(false);
                }
                catch (CodeHostException gone) when (gone.Code == CodeHostFailures.NotFound)
                {
                    reported[row.Number] = null;
                }
            }
        }
        catch (BudgetExhausted)
        {
            return new ProjectPollOutcome(ProjectPollStatus.OutOfBudget);
        }
        catch (CodeHostException failure)
        {
            return new ProjectPollOutcome(ProjectPollStatus.Failed, failure.Code);
        }

        var now = _time.GetUtcNow();
        var existing = await _pullRequests.FindTrackedByNumbersAsync(project.Id, [.. listed.Keys], cancellationToken).ConfigureAwait(false);
        int created = 0, updated = 0, closed = 0;
        foreach (var item in listed.Values)
        {
            var row = existing.FirstOrDefault(r => r.Number == item.Observed.Number);
            if (row is null)
            {
                row = PullRequest.FirstSeen(_ids.NewId(), project.Id, project.FullKey, item.Observed, now);
                _pullRequests.Add(row);
                Publish(SourcesEvents.PullRequestCreated, row, null);
                created++;
            }
            else if (row.Observe(project.FullKey, item.Observed, now) == PullRequestChange.Updated)
            {
                Publish(SourcesEvents.PullRequestUpdated, row, row.HeadCommit);
                updated++;
            }
        }

        foreach (var row in open.Where(r => !listed.ContainsKey(r.Number)))
        {
            var answer = reported[row.Number];
            if (answer is { State: PullRequestState.Open })
            {
                // The host still lists it as open although the page did not (a list that moved while it was read): it stays open.
                if (row.Observe(project.FullKey, answer.Observed, now) == PullRequestChange.Updated)
                {
                    Publish(SourcesEvents.PullRequestUpdated, row, row.HeadCommit);
                    updated++;
                }

                continue;
            }

            if (row.Close(answer?.State ?? PullRequestState.Gone, now) == PullRequestChange.Closed)
            {
                Publish(SourcesEvents.PullRequestClosed, row, null);
                closed++;
            }
        }

        if (project.Refresh(repository.Name, defaultBranch))
        {
            project.UpdatedAt = now;
            _outbox.Publish(SourcesEvents.ProjectUpdated, new ProjectEventData(project.Id, project.SourceId), project.Id.ToString());
        }

        project.RecordPollSuccess(now);
        try
        {
            await _unit.CommitAsync(cancellationToken).ConfigureAwait(false);
        }
        catch (Exception exception) when (exception is ConcurrencyConflictException or UniqueViolationException)
        {
            return new ProjectPollOutcome(ProjectPollStatus.Skipped);
        }

        return new ProjectPollOutcome(ProjectPollStatus.Ok, null, created, updated, closed);
    }

    private static CancellationToken Allow(RequestBudget budget, CancellationToken cancellationToken)
        => budget.TryTake() ? cancellationToken : throw new BudgetExhausted();

    private static EolentException TooSoon() => EolentException.Of("Sources.Refresh.TooSoon", 429, ("seconds", (int)RefreshGap.TotalSeconds));

    private void Publish(string type, PullRequest row, string? headCommit)
        => _outbox.Publish(type, new PullRequestEventData(row.Id, row.ProjectId, row.Number, headCommit, row.IsDraft), row.Id.ToString());

    private sealed class BudgetExhausted : Exception
    {
    }
}
