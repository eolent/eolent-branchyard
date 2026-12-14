using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Branchyard.Sources.Contracts;

namespace Branchyard.Templates.Tests;

/// <summary>The project lookup of <c>sources</c> replaced by a list: what the publish step needs to resolve a repository (PRD C3).</summary>
public sealed class FakeProjects : IProjectLookup
{
    private readonly List<ProjectInfo> _projects = [];

    /// <summary>Adds a project known by its keys; two with the same keys make the key ambiguous.</summary>
    public ProjectInfo Add(string hostKey, string repoKey, string state = "active")
    {
        var project = new ProjectInfo(Guid.CreateVersion7(), Guid.CreateVersion7(), "bitbucketServer", hostKey, repoKey, repoKey, $"https://git.example/{hostKey}/{repoKey}.git", "main", state);
        _projects.Add(project);
        return project;
    }

    /// <summary>The projects the acme examples of the tests name.</summary>
    public static FakeProjects WithAcme()
    {
        var projects = new FakeProjects();
        projects.Add("acme", "shop-migrator");
        projects.Add("acme", "shop-api");
        return projects;
    }

    /// <inheritdoc />
    public Task<ProjectInfo?> GetAsync(Guid id, CancellationToken cancellationToken) => Task.FromResult(_projects.FirstOrDefault(p => p.Id == id));

    /// <inheritdoc />
    public Task<IReadOnlyList<ProjectInfo>> GetManyAsync(IReadOnlyCollection<Guid> ids, CancellationToken cancellationToken)
        => Task.FromResult<IReadOnlyList<ProjectInfo>>([.. _projects.Where(p => ids.Contains(p.Id))]);

    /// <inheritdoc />
    public Task<IReadOnlyList<ProjectInfo>> SearchAsync(string text, int limit, CancellationToken cancellationToken) => throw new NotSupportedException();

    /// <inheritdoc />
    public Task<ProjectResolution> ResolveByKeyAsync(string hostKey, string repoKey, string? sourceName, CancellationToken cancellationToken)
    {
        var found = _projects.Where(p => p.HostKey == hostKey && p.RepoKey == repoKey).ToList();
        return Task.FromResult(found.Count switch
        {
            0 => new ProjectResolution(ProjectResolutionOutcome.NotFound, null),
            1 => new ProjectResolution(ProjectResolutionOutcome.Found, found[0]),
            _ => new ProjectResolution(ProjectResolutionOutcome.Ambiguous, null),
        });
    }
}
