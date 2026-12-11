using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Branchyard.Sources.Contracts;
using Branchyard.Sources.Domain;
using Eolent.Kernel.Errors;
using Eolent.Kernel.Identifiers;
using Eolent.Kernel.Outbox;
using Eolent.Kernel.Persistence;
using Eolent.Kernel.Validation;
using FluentValidation;

namespace Branchyard.Sources.Application;

/// <summary>What a client sends to add a repository as a project (PRD P1, P2). Not followed unless it says so.</summary>
/// <param name="SourceId">The source it lives on.</param>
/// <param name="HostKey">The host's grouping key.</param>
/// <param name="RepoKey">The host's repository name or slug.</param>
/// <param name="Name">The display name.</param>
/// <param name="CloneUrl">The address the container engine clones from.</param>
/// <param name="WebUrl">The address a person opens.</param>
/// <param name="DefaultBranch">The default branch, when known.</param>
/// <param name="IsFollowed">Whether to poll it; true when omitted (PRD P3).</param>
public sealed record CreateProject(Guid SourceId, string HostKey, string RepoKey, string Name, string CloneUrl, string? WebUrl, string? DefaultBranch, bool? IsFollowed);

/// <summary>A JSON Merge Patch of a project: its display name and whether it is followed (PRD P3).</summary>
public sealed class UpdateProject
{
    /// <summary>The new display name.</summary>
    public string? Name { get; init; }

    /// <summary>Follow or stop following.</summary>
    public bool? IsFollowed { get; init; }

    /// <summary>The wire names of the properties that were sent as null; none may be cleared.</summary>
    [System.Text.Json.Serialization.JsonIgnore]
    public IReadOnlySet<string> Cleared { get; init; } = new HashSet<string>();
}

/// <summary>The rules of a new project.</summary>
public sealed class CreateProjectValidator : AbstractValidator<CreateProject>
{
    /// <summary>Creates the validator.</summary>
    public CreateProjectValidator()
    {
        RuleFor(static e => e.SourceId).NotEmpty();
        RuleFor(static e => e.HostKey).NotEmpty().MaximumLength(200);
        RuleFor(static e => e.RepoKey).NotEmpty().MaximumLength(200);
        RuleFor(static e => e.Name).NotEmpty().MaximumLength(255);
        RuleFor(static e => e.CloneUrl).NotEmpty().MaximumLength(500);
        RuleFor(static e => e.WebUrl).MaximumLength(500);
        RuleFor(static e => e.DefaultBranch).MaximumLength(255);
    }
}

/// <summary>The use cases of projects (PRD P1 to P4) and the lookup other modules use (PRD K1, K5).</summary>
public sealed class ProjectService : IProjectLookup
{
    private readonly IProjectStore _store;
    private readonly ISourceStore _sources;
    private readonly IUnitOfWork _unit;
    private readonly IIdGenerator _ids;
    private readonly TimeProvider _time;
    private readonly IOutbox _outbox;
    private readonly ISourcesConfiguration _configuration;

    /// <summary>Creates the service.</summary>
    public ProjectService(IProjectStore store, ISourceStore sources, IUnitOfWork unit, IIdGenerator ids, TimeProvider time, IOutbox outbox, ISourcesConfiguration configuration)
    {
        ArgumentNullException.ThrowIfNull(store);
        ArgumentNullException.ThrowIfNull(sources);
        ArgumentNullException.ThrowIfNull(unit);
        ArgumentNullException.ThrowIfNull(ids);
        ArgumentNullException.ThrowIfNull(time);
        ArgumentNullException.ThrowIfNull(outbox);
        ArgumentNullException.ThrowIfNull(configuration);
        (_store, _sources, _unit, _ids, _time, _outbox, _configuration) = (store, sources, unit, ids, time, outbox, configuration);
    }

    /// <summary>Adds a repository as a project. A repository is added at most once per source, whatever the case of its keys and whatever its display name (PRD P1).</summary>
    public async Task<Project> CreateAsync(CreateProject request, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);
        new CreateProjectValidator().Validate(request).ThrowIfInvalid();
        if (await _sources.GetAsync(request.SourceId, cancellationToken).ConfigureAwait(false) is null)
        {
            throw new EolentValidationException([new ValidationItem("Sources.Project.SourceNotFound", "/sourceId")]);
        }

        // The clone address is where the container engine fetches code from and the web address is a link a person opens: both follow the rules of a source's address (https, an allowed host name,
        // no user name or password in it), so a project cannot point the engine at a host the installation did not allow (PRD S1, S6, H8), nor carry a credential or a script link.
        var rules = await _configuration.GetAddressRulesAsync(cancellationToken).ConfigureAwait(false);
        var problems = new List<ValidationItem>();
        if (SourceAddressPolicy.Check(request.CloneUrl, rules.AllowInsecureHttp, rules.AllowedHostNames) is { } cloneProblem)
        {
            problems.Add(new ValidationItem(cloneProblem, "/cloneUrl"));
        }

        if (!string.IsNullOrWhiteSpace(request.WebUrl) && SourceAddressPolicy.Check(request.WebUrl, rules.AllowInsecureHttp, rules.AllowedHostNames) is { } webProblem)
        {
            problems.Add(new ValidationItem(webProblem, "/webUrl"));
        }

        if (problems.Count > 0)
        {
            throw new EolentValidationException(problems);
        }

        var now = _time.GetUtcNow();
        var project = new Project
        {
            Id = _ids.NewId(),
            SourceId = request.SourceId,
            HostKey = ComparisonKey.Of(request.HostKey),
            RepoKey = ComparisonKey.Of(request.RepoKey),
            Name = request.Name.Trim(),
            CloneUrl = request.CloneUrl.Trim(),
            WebUrl = string.IsNullOrWhiteSpace(request.WebUrl) ? null : request.WebUrl.Trim(),
            DefaultBranch = request.DefaultBranch?.Trim(),
            IsFollowed = request.IsFollowed ?? true,
            CreatedAt = now,
            UpdatedAt = now,
        };
        if (await _store.FindAsync(project.SourceId, project.HostKey, project.RepoKey, cancellationToken).ConfigureAwait(false) is { } existing)
        {
            throw new EolentValidationException([new ValidationItem("Sources.Project.Exists", "/repoKey", null, new Dictionary<string, object?> { ["existingId"] = existing.Id })]);
        }

        _store.Add(project);
        Publish(SourcesEvents.ProjectCreated, project);
        await CommitAsync(cancellationToken).ConfigureAwait(false);
        return project;
    }

    /// <summary>One project; <see cref="EolentException.NotFound"/> when there is none.</summary>
    public async Task<Project> GetRequiredAsync(Guid id, CancellationToken cancellationToken)
        => await _store.GetAsync(id, cancellationToken).ConfigureAwait(false) ?? throw EolentException.NotFound();

    /// <summary>Applies a change to a loaded project (PRD P3): its display name, and following or not. A deactivated project cannot be followed (PRD P4).</summary>
    public async Task UpdateAsync(Project project, UpdateProject change, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(project);
        ArgumentNullException.ThrowIfNull(change);
        foreach (var name in new[] { "name", "isFollowed" })
        {
            if (change.Cleared.Contains(name))
            {
                throw new EolentValidationException([ValidationItem.Required("/" + name)]);
            }
        }

        if (change.Name is not null && (string.IsNullOrWhiteSpace(change.Name) || change.Name.Trim().Length > 255))
        {
            throw new EolentValidationException([ValidationItem.Invalid("/name")]);
        }

        if (change.IsFollowed == true && !project.IsActive)
        {
            throw new EolentValidationException([new ValidationItem("Sources.Project.Deactivated", "/isFollowed")]);
        }

        var changed = false;
        if (change.Name is not null && change.Name.Trim() != project.Name)
        {
            project.Name = change.Name.Trim();
            changed = true;
        }

        if (change.IsFollowed is { } followed && followed != project.IsFollowed)
        {
            project.SetFollowed(followed);
            changed = true;
        }

        if (changed)
        {
            project.UpdatedAt = _time.GetUtcNow();
            Publish(SourcesEvents.ProjectUpdated, project);
        }

        await CommitAsync(cancellationToken).ConfigureAwait(false);
    }

    /// <summary>Deactivates a project; it is no longer followed (PRD P4).</summary>
    public async Task DeactivateAsync(Project project, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(project);
        if (project.IsActive)
        {
            project.Deactivate();
            project.UpdatedAt = _time.GetUtcNow();
            Publish(SourcesEvents.ProjectDeactivated, project);
        }

        await CommitAsync(cancellationToken).ConfigureAwait(false);
    }

    /// <summary>Reactivates a project; it is not followed again until asked (PRD P4).</summary>
    public async Task ReactivateAsync(Project project, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(project);
        if (!project.IsActive)
        {
            project.Reactivate();
            project.UpdatedAt = _time.GetUtcNow();
            Publish(SourcesEvents.ProjectReactivated, project);
        }

        await CommitAsync(cancellationToken).ConfigureAwait(false);
    }

    /// <summary>A page of the list, newest first.</summary>
    public Task<Page<Project>> ListAsync(int limit, ListPosition? after, ProjectFilter filter, CancellationToken cancellationToken) => _store.ListAsync(limit, after, filter, cancellationToken);

    /// <summary>How many projects pass the filter.</summary>
    public Task<int> CountAsync(ProjectFilter filter, CancellationToken cancellationToken) => _store.CountAsync(filter, cancellationToken);

    /// <inheritdoc />
    public async Task<ProjectInfo?> GetAsync(Guid id, CancellationToken cancellationToken)
    {
        var found = await InfoAsync(await _store.GetManyAsync([id], cancellationToken).ConfigureAwait(false), cancellationToken).ConfigureAwait(false);
        return found.Count > 0 ? found[0] : null;
    }

    /// <inheritdoc />
    public async Task<IReadOnlyList<ProjectInfo>> GetManyAsync(IReadOnlyCollection<Guid> ids, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(ids);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(ids.Count, IProjectLookup.MaxItems);
        return await InfoAsync(await _store.GetManyAsync(ids, cancellationToken).ConfigureAwait(false), cancellationToken).ConfigureAwait(false);
    }

    /// <inheritdoc />
    public async Task<IReadOnlyList<ProjectInfo>> SearchAsync(string text, int limit, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(text);
        ArgumentOutOfRangeException.ThrowIfLessThan(limit, 1);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(limit, IProjectLookup.MaxItems);

        // A blank search finds nothing: a search is not a list.
        return string.IsNullOrWhiteSpace(text)
            ? []
            : await InfoAsync(await _store.SearchAsync(text.Trim(), limit, cancellationToken).ConfigureAwait(false), cancellationToken).ConfigureAwait(false);
    }

    /// <inheritdoc />
    public async Task<ProjectResolution> ResolveByKeyAsync(string hostKey, string repoKey, string? sourceName, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(hostKey);
        ArgumentNullException.ThrowIfNull(repoKey);
        var host = ComparisonKey.Of(hostKey);
        var repo = ComparisonKey.Of(repoKey);
        if (!string.IsNullOrWhiteSpace(sourceName))
        {
            // With the source's name the answer is exactly one project or none (PRD K5): the name's key finds the source, the unique index finds the project.
            var source = await _sources.FindByNameKeyAsync(ComparisonKey.Of(sourceName), null, cancellationToken).ConfigureAwait(false);
            var found = source is null ? null : await _store.FindAsync(source.Id, host, repo, cancellationToken).ConfigureAwait(false);
            return found is null
                ? new ProjectResolution(ProjectResolutionOutcome.NotFound, null)
                : new ProjectResolution(ProjectResolutionOutcome.Found, (await InfoAsync([found], cancellationToken).ConfigureAwait(false))[0]);
        }

        var matches = await _store.FindByKeysAsync(host, repo, 2, cancellationToken).ConfigureAwait(false);
        return matches.Count switch
        {
            0 => new ProjectResolution(ProjectResolutionOutcome.NotFound, null),
            1 => new ProjectResolution(ProjectResolutionOutcome.Found, (await InfoAsync(matches, cancellationToken).ConfigureAwait(false))[0]),
            _ => new ProjectResolution(ProjectResolutionOutcome.Ambiguous, null),
        };
    }

    private async Task<IReadOnlyList<ProjectInfo>> InfoAsync(IReadOnlyList<Project> projects, CancellationToken cancellationToken)
    {
        if (projects.Count == 0)
        {
            return [];
        }

        var kinds = (await _sources.GetManyAsync([.. projects.Select(static p => p.SourceId).Distinct()], cancellationToken).ConfigureAwait(false)).ToDictionary(static s => s.Id, static s => s.Kind);
        return [.. projects.Select(p => new ProjectInfo(p.Id, p.SourceId, kinds.GetValueOrDefault(p.SourceId, string.Empty), p.HostKey, p.RepoKey, p.Name, p.CloneUrl, p.DefaultBranch, p.Status))];
    }

    private async Task CommitAsync(CancellationToken cancellationToken)
    {
        try
        {
            await _unit.CommitAsync(cancellationToken).ConfigureAwait(false);
        }
        catch (UniqueViolationException)
        {
            // Two requests raced past the check: the unique index of the ERD decided (PRD P1).
            throw new EolentValidationException([new ValidationItem("Sources.Project.Duplicate", "/repoKey")]);
        }
    }

    private void Publish(string type, Project project) => _outbox.Publish(type, new ProjectEventData(project.Id, project.SourceId), project.Id.ToString());
}
