using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using Branchyard.Sources.Domain;
using Eolent.Kernel.Errors;
using Eolent.Kernel.Identifiers;
using Eolent.Kernel.Outbox;
using Eolent.Kernel.Persistence;
using Eolent.Kernel.Settings;
using Eolent.Kernel.Validation;
using FluentValidation;

namespace Branchyard.Sources.Application;

/// <summary>What a client sends to connect a code host (PRD S1). The password is written and never read back.</summary>
/// <param name="Kind">The kind of host; <c>bitbucketServer</c> when omitted.</param>
/// <param name="Name">The display name.</param>
/// <param name="BaseUrl">The address of the host.</param>
/// <param name="AuthScheme">The authentication scheme; <c>basic</c> when omitted.</param>
/// <param name="Username">The user name.</param>
/// <param name="Password">The password.</param>
public sealed record CreateSource(string? Kind, string Name, string BaseUrl, string? AuthScheme, string Username, string Password)
{
    /// <summary>Only the name of the type: a record would print its values, and one of them is a secret.</summary>
    public override string ToString() => nameof(CreateSource);
}

/// <summary>A JSON Merge Patch of a source: an absent property is left alone. The credential can be replaced, never cleared by a person (PRD S6: a change of the address or the user name clears it).</summary>
public sealed class UpdateSource
{
    /// <summary>The new display name.</summary>
    public string? Name { get; init; }

    /// <summary>The new address.</summary>
    public string? BaseUrl { get; init; }

    /// <summary>The new user name.</summary>
    public string? Username { get; init; }

    /// <summary>The new password.</summary>
    public string? Password { get; init; }

    /// <summary>The wire names of the properties that were sent as null: none of the properties above may be cleared.</summary>
    [System.Text.Json.Serialization.JsonIgnore]
    public IReadOnlySet<string> Cleared { get; init; } = new HashSet<string>();

    /// <summary>Only the name of the type: it may hold a password.</summary>
    public override string ToString() => nameof(UpdateSource);
}

/// <summary>The lengths of the columns (ERD section 3).</summary>
public static class SourceLimits
{
    /// <summary>The longest display name.</summary>
    public const int Name = 100;

    /// <summary>The longest address.</summary>
    public const int BaseUrl = 500;

    /// <summary>The longest user name.</summary>
    public const int Username = 200;

    /// <summary>The longest password.</summary>
    public const int Password = 4000;

    /// <summary>The longest text of a kind, scheme, status or version.</summary>
    public const int Code = 50;

    /// <summary>The longest stored poll error.</summary>
    public const int PollError = 500;
}

/// <summary>The rules of a new source.</summary>
public sealed class CreateSourceValidator : AbstractValidator<CreateSource>
{
    /// <summary>Creates the validator.</summary>
    public CreateSourceValidator()
    {
        RuleFor(static e => e.Kind).Must(static k => k is null || SourceKinds.IsKnown(k)).WithMessage("The kind is not supported.");
        RuleFor(static e => e.Name).NotEmpty().MaximumLength(SourceLimits.Name);
        RuleFor(static e => e.BaseUrl).NotEmpty().MaximumLength(SourceLimits.BaseUrl);
        RuleFor(static e => e.AuthScheme).Must(static s => s is null || AuthSchemes.IsKnown(s)).WithMessage("The scheme is not supported.");
        RuleFor(static e => e.Username).NotEmpty().MaximumLength(SourceLimits.Username);
        RuleFor(static e => e.Password).NotEmpty().MaximumLength(SourceLimits.Password);
    }
}

/// <summary>The rules of a change of a source.</summary>
public sealed class UpdateSourceValidator : AbstractValidator<UpdateSource>
{
    /// <summary>Creates the validator.</summary>
    public UpdateSourceValidator()
    {
        When(static e => e.Name is not null, () => RuleFor(static e => e.Name!).NotEmpty().MaximumLength(SourceLimits.Name));
        When(static e => e.BaseUrl is not null, () => RuleFor(static e => e.BaseUrl!).NotEmpty().MaximumLength(SourceLimits.BaseUrl));
        When(static e => e.Username is not null, () => RuleFor(static e => e.Username!).NotEmpty().MaximumLength(SourceLimits.Username));
        When(static e => e.Password is not null, () => RuleFor(static e => e.Password!).NotEmpty().MaximumLength(SourceLimits.Password));
    }
}

/// <summary>The use cases of sources (PRD S1 to S6, X1). A use case validates, changes the entity and commits through the unit of work; the Api layer only translates HTTP.</summary>
public sealed class SourceService
{
    private readonly ISourceStore _store;
    private readonly IUnitOfWork _unit;
    private readonly IIdGenerator _ids;
    private readonly TimeProvider _time;
    private readonly RecordSecret _secrets;
    private readonly IOutbox _outbox;
    private readonly ISourcesConfiguration _configuration;

    /// <summary>Creates the service.</summary>
    public SourceService(ISourceStore store, IUnitOfWork unit, IIdGenerator ids, TimeProvider time, RecordSecret secrets, IOutbox outbox, ISourcesConfiguration configuration)
    {
        ArgumentNullException.ThrowIfNull(store);
        ArgumentNullException.ThrowIfNull(unit);
        ArgumentNullException.ThrowIfNull(ids);
        ArgumentNullException.ThrowIfNull(time);
        ArgumentNullException.ThrowIfNull(secrets);
        ArgumentNullException.ThrowIfNull(outbox);
        ArgumentNullException.ThrowIfNull(configuration);
        (_store, _unit, _ids, _time, _secrets, _outbox, _configuration) = (store, unit, ids, time, secrets, outbox, configuration);
    }

    /// <summary>Connects a code host (PRD S1, S2, S6).</summary>
    public async Task<Source> CreateAsync(CreateSource request, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);
        new CreateSourceValidator().Validate(request).ThrowIfInvalid();
        var baseUrl = SourceAddressPolicy.Normalize(request.BaseUrl);
        await CheckAddressAsync(baseUrl, cancellationToken).ConfigureAwait(false);

        var now = _time.GetUtcNow();
        var source = new Source
        {
            Id = _ids.NewId(),
            Kind = request.Kind ?? SourceKinds.BitbucketServer,
            Name = request.Name.Trim(),
            BaseUrl = baseUrl,
            AuthScheme = request.AuthScheme ?? AuthSchemes.Basic,
            Username = request.Username.Trim(),
            Status = SourceStatus.NeedsCredential,
            CreatedAt = now,
            UpdatedAt = now,
        };
        source.NameKey = ComparisonKey.Of(source.Name);
        source.BaseUrlKey = SourceAddressPolicy.Key(baseUrl);
        await CheckUniqueAsync(source, cancellationToken).ConfigureAwait(false);
        source.SetCredential(_secrets.Protect(SourceSecrets.Password, source.Id, request.Password), now);
        _store.Add(source);
        Publish(SourcesEvents.SourceCreated, source);
        await CommitAsync(source, cancellationToken).ConfigureAwait(false);
        return source;
    }

    /// <summary>One source; <see cref="EolentException.NotFound"/> when there is none.</summary>
    public async Task<Source> GetRequiredAsync(Guid id, CancellationToken cancellationToken)
        => await _store.GetAsync(id, cancellationToken).ConfigureAwait(false) ?? throw EolentException.NotFound();

    /// <summary>Applies a change to a loaded source and saves it. The caller has already checked the version (PRD X1).</summary>
    public async Task UpdateAsync(Source source, UpdateSource change, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(source);
        ArgumentNullException.ThrowIfNull(change);
        foreach (var name in new[] { "name", "baseUrl", "username", "password" })
        {
            if (change.Cleared.Contains(name))
            {
                throw new EolentValidationException([ValidationItem.Required("/" + name)]);
            }
        }

        new UpdateSourceValidator().Validate(change).ThrowIfInvalid();

        // The checks run on a copy, so a refused change leaves the loaded source as it was.
        var candidate = new Source { Id = source.Id, Kind = source.Kind, Name = source.Name, NameKey = source.NameKey, BaseUrl = source.BaseUrl, BaseUrlKey = source.BaseUrlKey, Username = source.Username };
        if (change.Name is not null)
        {
            candidate.Name = change.Name.Trim();
            candidate.NameKey = ComparisonKey.Of(candidate.Name);
        }

        if (change.BaseUrl is not null)
        {
            candidate.BaseUrl = SourceAddressPolicy.Normalize(change.BaseUrl);
            candidate.BaseUrlKey = SourceAddressPolicy.Key(candidate.BaseUrl);
            if (candidate.BaseUrl != source.BaseUrl)
            {
                await CheckAddressAsync(candidate.BaseUrl, cancellationToken).ConfigureAwait(false);
            }
        }

        if (change.Username is not null)
        {
            candidate.Username = change.Username.Trim();
        }

        await CheckUniqueAsync(candidate, cancellationToken).ConfigureAwait(false);

        var now = _time.GetUtcNow();
        var changed = false;
        var sendsCredentialElsewhere = candidate.BaseUrl != source.BaseUrl || candidate.Username != source.Username;
        if (candidate.Name != source.Name)
        {
            (source.Name, source.NameKey) = (candidate.Name, candidate.NameKey);
            changed = true;
        }

        if (sendsCredentialElsewhere)
        {
            // PRD S6: the stored credential would be sent to another address or under another name, so it is cleared; the audit entry of the change carries the old and the new address.
            (source.BaseUrl, source.BaseUrlKey, source.Username) = (candidate.BaseUrl, candidate.BaseUrlKey, candidate.Username);
            source.ServerVersion = null;
            source.ClearCredential();
            changed = true;
        }

        if (change.Password is not null)
        {
            source.SetCredential(_secrets.Protect(SourceSecrets.Password, source.Id, change.Password), now);
            changed = true;
        }

        if (changed)
        {
            source.UpdatedAt = now;
            Publish(SourcesEvents.SourceUpdated, source);
        }

        await CommitAsync(source, cancellationToken).ConfigureAwait(false);
    }

    /// <summary>Switches polling off (PRD S4). Deactivating a deactivated source changes nothing.</summary>
    public async Task DeactivateAsync(Source source, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(source);
        if (source.Status != SourceStatus.Deactivated)
        {
            source.Deactivate();
            source.UpdatedAt = _time.GetUtcNow();
            Publish(SourcesEvents.SourceDeactivated, source);
        }

        await CommitAsync(source, cancellationToken).ConfigureAwait(false);
    }

    /// <summary>Reactivates a source (PRD S4): active when it has a credential, otherwise <c>needsCredential</c>.</summary>
    public async Task ReactivateAsync(Source source, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(source);
        if (source.Status == SourceStatus.Deactivated)
        {
            source.Reactivate();
            source.UpdatedAt = _time.GetUtcNow();
            Publish(SourcesEvents.SourceReactivated, source);
        }

        await CommitAsync(source, cancellationToken).ConfigureAwait(false);
    }

    /// <summary>A page of the list, newest first.</summary>
    public Task<Page<Source>> ListAsync(int limit, ListPosition? after, CancellationToken cancellationToken) => _store.ListAsync(limit, after, cancellationToken);

    /// <summary>How many sources there are.</summary>
    public Task<int> CountAsync(CancellationToken cancellationToken) => _store.CountAsync(cancellationToken);

    private async Task CheckAddressAsync(string baseUrl, CancellationToken cancellationToken)
    {
        var rules = await _configuration.GetAddressRulesAsync(cancellationToken).ConfigureAwait(false);
        if (SourceAddressPolicy.Check(baseUrl, rules.AllowInsecureHttp, rules.AllowedHostNames) is { } code)
        {
            throw new EolentValidationException([new ValidationItem(code, "/baseUrl")]);
        }
    }

    // PRD S2: the display name is unique, and so is the pair of kind and address, without regard to case. The database refuses a racing duplicate; this gives the message first.
    private async Task CheckUniqueAsync(Source candidate, CancellationToken cancellationToken)
    {
        var items = new List<ValidationItem>();
        if (await _store.FindByNameKeyAsync(candidate.NameKey, candidate.Id, cancellationToken).ConfigureAwait(false) is { } sameName)
        {
            items.Add(new ValidationItem("Sources.Source.NameExists", "/name", null, new Dictionary<string, object?> { ["existingId"] = sameName.Id }));
        }

        if (await _store.FindByAddressKeyAsync(candidate.Kind, candidate.BaseUrlKey, candidate.Id, cancellationToken).ConfigureAwait(false) is { } sameAddress)
        {
            items.Add(new ValidationItem("Sources.Source.AddressExists", "/baseUrl", null, new Dictionary<string, object?> { ["existingId"] = sameAddress.Id }));
        }

        if (items.Count > 0)
        {
            throw new EolentValidationException(items);
        }
    }

    private async Task CommitAsync(Source source, CancellationToken cancellationToken)
    {
        try
        {
            await _unit.CommitAsync(cancellationToken).ConfigureAwait(false);
        }
        catch (UniqueViolationException)
        {
            // Two requests raced past the check: the unique indexes of the ERD decided (PRD S2).
            throw new EolentValidationException([new ValidationItem("Sources.Source.Duplicate", "/name")]);
        }
    }

    private void Publish(string type, Source source) => _outbox.Publish(type, new SourceEventData(source.Id), source.Id.ToString());
}
