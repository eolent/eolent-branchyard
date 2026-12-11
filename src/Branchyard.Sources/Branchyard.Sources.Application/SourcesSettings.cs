using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Eolent.Kernel.Settings;

namespace Branchyard.Sources.Application;

/// <summary>The settings the module declares in its manifest (names with the module prefix, ADR 0004). All are set for the deployment.</summary>
public static class SourcesSettings
{
    /// <summary>The host names a source's address may name, separated by spaces, commas or semicolons. Empty by default: with an empty list no source can be created (PRD S6).</summary>
    public const string AllowedHostNames = "Sources.AllowedHostNames";

    /// <summary>Whether a source's address may be <c>http</c> instead of <c>https</c> (PRD S1). Off by default.</summary>
    public const string AllowInsecureHttp = "Sources.AllowInsecureHttp";

    /// <summary>The most requests one poll makes to one source (PRD H7).</summary>
    public const string MaxRequestsPerPoll = "Sources.MaxRequestsPerPoll";

    /// <summary>Splits the text of <see cref="AllowedHostNames"/> into lower-case host names.</summary>
    public static IReadOnlyList<string> ParseHostNames(string? text)
        => string.IsNullOrWhiteSpace(text)
            ? []
            : [.. text.Split([' ', ',', ';', '\t', '\r', '\n'], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).Select(static h => h.ToLowerInvariant()).Distinct(StringComparer.Ordinal)];
}

/// <summary>What the installation allows for the address of a source (PRD S1, S6).</summary>
/// <param name="AllowInsecureHttp">Whether an <c>http</c> address is accepted.</param>
/// <param name="AllowedHostNames">The host names an address may name; empty means no address is accepted.</param>
public sealed record SourceAddressRules(bool AllowInsecureHttp, IReadOnlyList<string> AllowedHostNames);

/// <summary>Where the use cases read the installation's settings from, so they can be tested without the settings module.</summary>
public interface ISourcesConfiguration
{
    /// <summary>The rules for the address of a source.</summary>
    Task<SourceAddressRules> GetAddressRulesAsync(CancellationToken cancellationToken);

    /// <summary>The most requests one poll makes to one source (PRD H7).</summary>
    Task<int> GetMaxRequestsPerPollAsync(CancellationToken cancellationToken);
}

/// <summary>The settings module as the source of <see cref="ISourcesConfiguration"/>.</summary>
public sealed class SettingsSourcesConfiguration : ISourcesConfiguration
{
    private readonly ISettings _settings;

    /// <summary>Creates the configuration.</summary>
    public SettingsSourcesConfiguration(ISettings settings)
    {
        ArgumentNullException.ThrowIfNull(settings);
        _settings = settings;
    }

    /// <inheritdoc />
    public async Task<int> GetMaxRequestsPerPollAsync(CancellationToken cancellationToken)
    {
        var value = await _settings.GetAsync<int>(SourcesSettings.MaxRequestsPerPoll, null, cancellationToken).ConfigureAwait(false);
        return value > 0 ? value : 200;
    }

    /// <inheritdoc />
    public async Task<SourceAddressRules> GetAddressRulesAsync(CancellationToken cancellationToken)
        => new(
            await _settings.GetAsync<bool>(SourcesSettings.AllowInsecureHttp, null, cancellationToken).ConfigureAwait(false),
            SourcesSettings.ParseHostNames(await _settings.GetAsync<string>(SourcesSettings.AllowedHostNames, null, cancellationToken).ConfigureAwait(false)));
}
