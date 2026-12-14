using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Branchyard.Sources.Contracts;
using Branchyard.Sources.Domain;
using Eolent.Kernel.Errors;

namespace Branchyard.Sources.Application;

/// <summary>The reads of pull requests (PRD R6) and the lookup other modules use (PRD K1, K2). Pull requests are written only by the poll.</summary>
public sealed class PullRequestService : IPullRequestLookup
{
    private readonly IPullRequestStore _store;
    private readonly IProjectStore _projects;
    private readonly ISourceStore _sources;

    /// <summary>Creates the service.</summary>
    public PullRequestService(IPullRequestStore store, IProjectStore projects, ISourceStore sources)
    {
        ArgumentNullException.ThrowIfNull(store);
        ArgumentNullException.ThrowIfNull(projects);
        ArgumentNullException.ThrowIfNull(sources);
        (_store, _projects, _sources) = (store, projects, sources);
    }

    /// <summary>One pull request; <see cref="EolentException.NotFound"/> when there is none.</summary>
    public async Task<PullRequest> GetRequiredAsync(Guid id, CancellationToken cancellationToken)
        => await _store.GetAsync(id, cancellationToken).ConfigureAwait(false) ?? throw EolentException.NotFound();

    /// <summary>
    /// A page of the list, newest host update first (PRD R6). The state defaults to <c>open</c> when <paramref name="filter"/> names none; an empty list of states asks for every state. A blank text or a blank
    /// state value filters nothing.
    /// </summary>
    public Task<Page<PullRequest>> ListAsync(int limit, ListPosition? after, PullRequestFilter filter, CancellationToken cancellationToken)
        => _store.ListAsync(limit, after, Normalize(filter), cancellationToken);

    /// <summary>How many pull requests pass the filter.</summary>
    public Task<int> CountAsync(PullRequestFilter filter, CancellationToken cancellationToken) => _store.CountAsync(Normalize(filter), cancellationToken);

    /// <inheritdoc />
    public async Task<PullRequestInfo?> GetAsync(Guid id, CancellationToken cancellationToken)
    {
        var found = await InfoAsync(await _store.GetManyAsync([id], cancellationToken).ConfigureAwait(false), cancellationToken).ConfigureAwait(false);
        return found.Count > 0 ? found[0] : null;
    }

    /// <inheritdoc />
    public async Task<IReadOnlyList<PullRequestInfo>> GetManyAsync(IReadOnlyCollection<Guid> ids, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(ids);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(ids.Count, IPullRequestLookup.MaxItems);
        return await InfoAsync(await _store.GetManyAsync(ids, cancellationToken).ConfigureAwait(false), cancellationToken).ConfigureAwait(false);
    }

    /// <inheritdoc />
    public async Task<IReadOnlyList<PullRequestInfo>> SearchAsync(Guid? projectId, string? state, string? text, int limit, CancellationToken cancellationToken)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(limit, 1);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(limit, IPullRequestLookup.MaxItems);
        if (state is not null && !PullRequestState.IsKnown(state))
        {
            throw new ArgumentOutOfRangeException(nameof(state), "Not a state of a pull request.");
        }

        var page = await _store.ListAsync(limit, null, Normalize(new PullRequestFilter(projectId, state is null ? null : [state], text)), cancellationToken).ConfigureAwait(false);
        return await InfoAsync(page.Items, cancellationToken).ConfigureAwait(false);
    }

    private static PullRequestFilter Normalize(PullRequestFilter filter)
    {
        ArgumentNullException.ThrowIfNull(filter);
        // Null states mean the default, open. An empty list means every state, but only when it is empty as it was given: a list of nothing but blank values filters nothing, which is the default again,
        // so a blank never widens the list to every state.
        var named = filter.States is null ? null : filter.States.Where(static s => !string.IsNullOrWhiteSpace(s)).Select(static s => s.Trim()).Distinct(StringComparer.Ordinal).ToList();
        IReadOnlyList<string> states = filter.States is { Count: > 0 } && named!.Count == 0 ? [PullRequestState.Open] : named ?? [PullRequestState.Open];
        var text = string.IsNullOrWhiteSpace(filter.Text) ? null : filter.Text.Trim();
        return new PullRequestFilter(filter.ProjectId, states, text);
    }

    private async Task<IReadOnlyList<PullRequestInfo>> InfoAsync(IReadOnlyList<PullRequest> pullRequests, CancellationToken cancellationToken)
    {
        if (pullRequests.Count == 0)
        {
            return [];
        }

        var projects = (await _projects.GetManyAsync([.. pullRequests.Select(static p => p.ProjectId).Distinct()], cancellationToken).ConfigureAwait(false)).ToDictionary(static p => p.Id);
        var kinds = (await _sources.GetManyAsync([.. projects.Values.Select(static p => p.SourceId).Distinct()], cancellationToken).ConfigureAwait(false)).ToDictionary(static s => s.Id, static s => s.Kind);
        var result = new List<PullRequestInfo>(pullRequests.Count);
        foreach (var pr in pullRequests)
        {
            if (projects.TryGetValue(pr.ProjectId, out var project))
            {
                result.Add(new PullRequestInfo(pr.Id, pr.ProjectId, project.Name, project.CloneUrl, kinds.GetValueOrDefault(project.SourceId, string.Empty), pr.Number, pr.Title, pr.SourceBranch, pr.HeadCommit, pr.State, pr.IsFromFork, pr.TargetBranch, pr.IsDraft));
            }
        }

        return result;
    }
}
