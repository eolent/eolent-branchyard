using System;
using System.Collections.Generic;
using FluentValidation;

namespace Branchyard.Environments.Application;

/// <summary>The ref a person chose for one built component (PRD L2): a pull request, a branch by name, or neither for the repository's default branch.</summary>
/// <param name="Component">The component's name in the template version.</param>
/// <param name="PullRequestId">A <c>sources</c> pull request, or null.</param>
/// <param name="Branch">A branch by name, or null. Not together with <paramref name="PullRequestId"/>.</param>
/// <param name="Pinned">For a pull request: true keeps the commit it has now, false (the default) follows its head (PRD L4). Null keeps what the last deployment had.</param>
public sealed record ComponentChoice(string Component, Guid? PullRequestId, string? Branch, bool? Pinned = null);

/// <summary>What a client sends to create an environment and deploy it (PRD E1, L1, L2).</summary>
/// <param name="Name">The name, unique among the environments that are not destroyed (PRD E2).</param>
/// <param name="TemplateVersionId">A published version of an active template.</param>
/// <param name="HostName">The host name asked for, or null for the first free one of the pool.</param>
/// <param name="Components">The refs of the built components; a component that is not listed runs its repository's default branch.</param>
/// <param name="ExpiryWorkdays">How many workdays it lives (PRD E5), or null for the default; at most the longest life. Not together with <paramref name="KeepReason"/>.</param>
/// <param name="KeepReason">Why it is kept running without an expiry (PRD E9), or null for one that expires. Needs the permission to keep environments.</param>
public sealed record CreateEnvironment(string Name, Guid TemplateVersionId, string? HostName, IReadOnlyList<ComponentChoice>? Components, int? ExpiryWorkdays = null, string? KeepReason = null);

/// <summary>What a client sends to keep an environment running without an expiry (PRD E9).</summary>
/// <param name="Reason">Why, for the people who wonder later whether it can go.</param>
public sealed record KeepEnvironment(string Reason);

/// <summary>The moment, the grace period and the queue that what is shown with an environment is computed from.</summary>
/// <param name="Now">The moment.</param>
/// <param name="Grace">The grace period in workdays.</param>
/// <param name="Positions">The position of each environment that waits for capacity, 1 for the next.</param>
public sealed record EnvironmentClock(DateTimeOffset Now, int Grace, IReadOnlyDictionary<Guid, int> Positions);

/// <summary>What a client sends to extend an environment (PRD E5).</summary>
/// <param name="Workdays">The workdays to add to its expiry (or to now, when it has passed).</param>
public sealed record ExtendEnvironment(int Workdays);

/// <summary>What a client sends to deploy an environment again, with the same refs resolved anew or with other ones (PRD L5, D1).</summary>
/// <param name="Components">The refs of the built components to change; a component that is not listed keeps the ref of the last deployment, resolved to its head now.</param>
public sealed record RedeployEnvironment(IReadOnlyList<ComponentChoice>? Components);

/// <summary>What a client sends to start a stopped environment: the refs to change, as for a redeploy (PRD E6, L5).</summary>
/// <param name="Components">The refs of the built components to change; a component that is not listed keeps the ref of the last deployment, resolved to its head now.</param>
public sealed record StartEnvironment(IReadOnlyList<ComponentChoice>? Components);

/// <summary>The kinds of ref of a slot (ERD Slot.refKind).</summary>
public static class RefKinds
{
    /// <summary>The repository's default branch.</summary>
    public const string DefaultBranch = "defaultBranch";

    /// <summary>A branch by name.</summary>
    public const string Branch = "branch";

    /// <summary>A pull request's source branch.</summary>
    public const string PullRequest = "pullRequest";
}

/// <summary>What one deployment used for one built component (ERD DeploymentSlot): the snapshot of the ref and the commit (PRD D2, ADR 0009 rule 4).</summary>
/// <param name="Component">The component's name.</param>
/// <param name="RefKind">See <see cref="RefKinds"/>.</param>
/// <param name="ProjectId">The <c>sources</c> project.</param>
/// <param name="ProjectKey"><c>hostKey/repoKey</c>.</param>
/// <param name="CloneUrl">The clone address.</param>
/// <param name="Branch">The branch.</param>
/// <param name="Commit">The commit it resolved to.</param>
/// <param name="PullRequestId">The pull request, for <see cref="RefKinds.PullRequest"/>.</param>
/// <param name="PullRequestNumber">Its number.</param>
/// <param name="PullRequestTitle">Its title.</param>
/// <param name="Pinned">A pull request slot that is pinned stays on its commit; one that is not follows the head of the pull request (PRD L4).</param>
public sealed record DeploymentSlot(
    string Component,
    string RefKind,
    Guid ProjectId,
    string ProjectKey,
    string CloneUrl,
    string Branch,
    string Commit,
    Guid? PullRequestId = null,
    int? PullRequestNumber = null,
    string? PullRequestTitle = null,
    bool Pinned = false);

/// <summary>The limits of the columns (ERD Environment).</summary>
public static class EnvironmentLimits
{
    /// <summary>The longest log tail of a deployment (ERD Deployment.logTail).</summary>
    public const int LogTail = 64000;

    /// <summary>The longest follow notice.</summary>
    public const int FollowNotice = 200;

    /// <summary>The longest reason for keeping an environment.</summary>
    public const int KeptReason = 200;

    /// <summary>The longest name.</summary>
    public const int Name = 100;

    /// <summary>The longest host name.</summary>
    public const int HostName = 20;

    /// <summary>The longest stored failure summary.</summary>
    public const int FailureSummary = 4000;

    /// <summary>The longest observation note.</summary>
    public const int ObservationNote = 500;

    /// <summary>The longest branch name.</summary>
    public const int Branch = 255;
}

/// <summary>The rules of a new environment that need nothing but the request.</summary>
public sealed class CreateEnvironmentValidator : AbstractValidator<CreateEnvironment>
{
    /// <summary>Creates the validator.</summary>
    public CreateEnvironmentValidator()
    {
        RuleFor(static e => e.Name).NotEmpty().MaximumLength(EnvironmentLimits.Name).Must(static n => n is null || n.Trim().Length > 0);
        RuleFor(static e => e.TemplateVersionId).NotEmpty();
        RuleFor(static e => e.HostName).MaximumLength(EnvironmentLimits.HostName);
        RuleForEach(static e => e.Components).SetValidator(new ComponentChoiceValidator());
        RuleFor(static e => e.ExpiryWorkdays).GreaterThan(0).When(static e => e.ExpiryWorkdays is not null);
        RuleFor(static e => e.ExpiryWorkdays).Null().When(static e => e.KeepReason is not null); // kept means no expiry: asking for both is a mistake
        RuleFor(static e => e.KeepReason).NotEmpty().MaximumLength(EnvironmentLimits.KeptReason).When(static e => e.KeepReason is not null);
    }
}

/// <summary>The rules of an extension that need nothing but the request.</summary>
public sealed class ExtendEnvironmentValidator : AbstractValidator<ExtendEnvironment>
{
    /// <summary>Creates the validator.</summary>
    public ExtendEnvironmentValidator() => RuleFor(static e => e.Workdays).InclusiveBetween(1, 100); // a sanity cap: the longest life is the setting, checked against the total from now by the use case
}

/// <summary>The rules of keeping an environment that need nothing but the request.</summary>
public sealed class KeepEnvironmentValidator : AbstractValidator<KeepEnvironment>
{
    /// <summary>Creates the validator.</summary>
    public KeepEnvironmentValidator() => RuleFor(static e => e.Reason).NotEmpty().MaximumLength(EnvironmentLimits.KeptReason);
}

/// <summary>The rules of a redeploy that need nothing but the request.</summary>
public sealed class RedeployEnvironmentValidator : AbstractValidator<RedeployEnvironment>
{
    /// <summary>Creates the validator.</summary>
    public RedeployEnvironmentValidator() => RuleForEach(static e => e.Components).SetValidator(new ComponentChoiceValidator());
}

/// <summary>The rules of a start that need nothing but the request.</summary>
public sealed class StartEnvironmentValidator : AbstractValidator<StartEnvironment>
{
    /// <summary>Creates the validator.</summary>
    public StartEnvironmentValidator() => RuleForEach(static e => e.Components).SetValidator(new ComponentChoiceValidator());
}

/// <summary>One choice: a component, and at most one of a pull request and a branch.</summary>
public sealed class ComponentChoiceValidator : AbstractValidator<ComponentChoice>
{
    /// <summary>Creates the validator.</summary>
    public ComponentChoiceValidator()
    {
        RuleFor(static c => c.Component).NotEmpty().MaximumLength(30);
        RuleFor(static c => c.Branch).MaximumLength(EnvironmentLimits.Branch);
        RuleFor(static c => c).Must(static c => c.PullRequestId is null || string.IsNullOrWhiteSpace(c.Branch)).OverridePropertyName("branch");
    }
}

/// <summary>The preview of an environment (PRD D9): the rendering it would be deployed with now, secrets as placeholders.</summary>
/// <param name="Compose">The rendered Compose file.</param>
/// <param name="Digest">Its SHA-256, as a deployment records it.</param>
/// <param name="Slots">The refs the rendering was made for, resolved now.</param>
public sealed record EnvironmentPreview(string Compose, string Digest, IReadOnlyList<DeploymentSlot> Slots);
