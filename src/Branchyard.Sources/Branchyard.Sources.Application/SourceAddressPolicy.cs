using System;
using System.Collections.Generic;
using Branchyard.Sources.Domain;

namespace Branchyard.Sources.Application;

/// <summary>
/// The rules about the address of a source (PRD S1 and S6, H8): an absolute <c>https</c> address (<c>http</c> only when the installation allows it), naming a host from the installation's list of allowed host names, with no
/// user name, password, query or fragment in it (the credential has its own place and must never travel in the address). With no allowed host names no address is accepted. Pure, so it is tested without a host.
/// </summary>
public static class SourceAddressPolicy
{
    /// <summary>Why an address is refused; each code has a message in the module's resources.</summary>
    public static class Codes
    {
        /// <summary>Not an absolute <c>http</c> or <c>https</c> address, or it carries a user name, password, query or fragment.</summary>
        public const string Invalid = "Sources.Source.AddressInvalid";

        /// <summary>An <c>http</c> address while the setting does not allow it.</summary>
        public const string NotHttps = "Sources.Source.AddressNotHttps";

        /// <summary>The installation has set no allowed host names, so no source can be created (PRD S6).</summary>
        public const string NoAllowedHosts = "Sources.Source.NoAllowedHostNames";

        /// <summary>The host name is not on the list.</summary>
        public const string HostNotAllowed = "Sources.Source.HostNotAllowed";
    }

    /// <summary>The address as it is stored: trimmed, without a trailing slash (ERD, Source.baseUrl).</summary>
    public static string Normalize(string baseUrl)
    {
        ArgumentNullException.ThrowIfNull(baseUrl);
        return baseUrl.Trim().TrimEnd('/');
    }

    /// <summary>The code of the first rule <paramref name="baseUrl"/> breaks, or null when it is acceptable.</summary>
    public static string? Check(string baseUrl, bool allowInsecureHttp, IReadOnlyCollection<string> allowedHostNames)
    {
        ArgumentNullException.ThrowIfNull(baseUrl);
        ArgumentNullException.ThrowIfNull(allowedHostNames);
        if (!Uri.TryCreate(Normalize(baseUrl), UriKind.Absolute, out var uri)
            || (uri.Scheme != Uri.UriSchemeHttps && uri.Scheme != Uri.UriSchemeHttp)
            || !string.IsNullOrEmpty(uri.UserInfo) || !string.IsNullOrEmpty(uri.Query) || !string.IsNullOrEmpty(uri.Fragment)
            || string.IsNullOrEmpty(uri.Host))
        {
            return Codes.Invalid;
        }

        if (uri.Scheme == Uri.UriSchemeHttp && !allowInsecureHttp)
        {
            return Codes.NotHttps;
        }

        if (allowedHostNames.Count == 0)
        {
            return Codes.NoAllowedHosts;
        }

        var host = uri.IdnHost.ToLowerInvariant();
        foreach (var allowed in allowedHostNames)
        {
            if (string.Equals(allowed, host, StringComparison.Ordinal))
            {
                return null;
            }
        }

        return Codes.HostNotAllowed;
    }

    /// <summary>The comparison key of an address (ERD section 2).</summary>
    public static string Key(string baseUrl) => ComparisonKey.Of(baseUrl);
}
