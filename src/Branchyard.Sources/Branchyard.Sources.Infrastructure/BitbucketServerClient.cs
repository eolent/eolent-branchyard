using System;
using System.Collections.Generic;
using System.Globalization;
using System.Net;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using Branchyard.Sources.Application;
using Branchyard.Sources.Domain;

namespace Branchyard.Sources.Infrastructure;

/// <summary>
/// The code host client for Atlassian Bitbucket Server and Data Center (PRD H2 to H6; ERD section 7). It reads version 1.0 of the host's REST interface as the oldest supported server, 4.4.1, answers it,
/// and the newer ones: a branch's head is <c>latestChangeset</c> in 4.x and <c>latestCommit</c> from 5.x, and fields it does not know are ignored. Every failure is a <see cref="CodeHostException"/> with a stable
/// name; the host's text never leaves this class, and neither does the authorisation, which is built per request from the connection and kept nowhere.
/// </summary>
public sealed class BitbucketServerClient : ICodeHostClient
{
    /// <summary>The oldest server version this client reads (PRD H6).</summary>
    public static readonly Version OldestSupported = new(4, 4, 1);

    private const int PageSize = 100;
    private const int MaxBranchPages = 20;
    private const string Api = "/rest/api/1.0";

    private readonly HttpClient _http;

    /// <summary>Creates the client over an HTTP client built by <c>AddEolentHttpClient</c> (time limits, repeats of reads, circuit, no redirects).</summary>
    public BitbucketServerClient(HttpClient http)
    {
        ArgumentNullException.ThrowIfNull(http);
        _http = http;
    }

    /// <inheritdoc />
    public async Task<string> TestConnectionAsync(CodeHostConnection connection, CancellationToken cancellationToken)
    {
        using var document = await GetAsync(connection, Api + "/application-properties", null, cancellationToken).ConfigureAwait(false);
        var version = Read(() => document.RootElement.GetProperty("version").GetString());
        if (string.IsNullOrWhiteSpace(version) || !TryParseVersion(version, out var parsed) || parsed < OldestSupported)
        {
            throw new CodeHostException(CodeHostFailures.UnsupportedAnswer);
        }

        return version;
    }

    /// <inheritdoc />
    public async Task<HostPage<HostRepository>> ListRepositoriesAsync(CodeHostConnection connection, string? hostKey, int start, CancellationToken cancellationToken)
    {
        var path = hostKey is null ? Api + "/repos" : $"{Api}/projects/{Segment(hostKey)}/repos";
        using var document = await GetAsync(connection, path, Paging(start), cancellationToken).ConfigureAwait(false);
        return Read(() => Page(document.RootElement, value => ToRepository(value)));
    }

    /// <inheritdoc />
    public async Task<HostRepository> GetRepositoryAsync(CodeHostConnection connection, string hostKey, string repoKey, CancellationToken cancellationToken)
    {
        using var document = await GetAsync(connection, $"{Api}/projects/{Segment(hostKey)}/repos/{Segment(repoKey)}", null, cancellationToken).ConfigureAwait(false);
        return Read(() => ToRepository(document.RootElement));
    }

    /// <inheritdoc />
    public async Task<string?> GetDefaultBranchAsync(CodeHostConnection connection, string hostKey, string repoKey, CancellationToken cancellationToken)
    {
        try
        {
            using var document = await GetAsync(connection, $"{Api}/projects/{Segment(hostKey)}/repos/{Segment(repoKey)}/branches/default", null, cancellationToken).ConfigureAwait(false);
            return Read(() => document.RootElement.GetProperty("displayId").GetString());
        }
        catch (CodeHostException failure) when (failure.Code == CodeHostFailures.NotFound)
        {
            return null; // a repository with no commits has no default branch
        }
    }

    /// <inheritdoc />
    public async Task<HostPage<HostPullRequest>> ListOpenPullRequestsAsync(CodeHostConnection connection, string hostKey, string repoKey, int start, CancellationToken cancellationToken)
    {
        var query = Paging(start) + "&state=OPEN&order=NEWEST";
        using var document = await GetAsync(connection, PullRequests(hostKey, repoKey), query, cancellationToken).ConfigureAwait(false);
        return Read(() => Page(document.RootElement, ToPullRequest));
    }

    /// <inheritdoc />
    public async Task<HostPullRequest> GetPullRequestAsync(CodeHostConnection connection, string hostKey, string repoKey, int number, CancellationToken cancellationToken)
    {
        using var document = await GetAsync(connection, $"{PullRequests(hostKey, repoKey)}/{number.ToString(CultureInfo.InvariantCulture)}", null, cancellationToken).ConfigureAwait(false);
        return Read(() => ToPullRequest(document.RootElement));
    }

    /// <inheritdoc />
    public async Task<string> GetBranchHeadAsync(CodeHostConnection connection, string hostKey, string repoKey, string branch, CancellationToken cancellationToken)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(branch);
        var path = $"{Api}/projects/{Segment(hostKey)}/repos/{Segment(repoKey)}/branches";

        // filterText matches a part of the name, so the exact branch is looked for in every page of the matches, up to a bound (PRD H7).
        var start = 0;
        for (var page = 0; page < MaxBranchPages; page++)
        {
            using var document = await GetAsync(connection, path, Paging(start) + "&filterText=" + Uri.EscapeDataString(branch), cancellationToken).ConfigureAwait(false);
            var found = Read(() =>
            {
                foreach (var value in document.RootElement.GetProperty("values").EnumerateArray())
                {
                    if (value.GetProperty("displayId").GetString() == branch)
                    {
                        return HeadOf(value) ?? throw new CodeHostException(CodeHostFailures.UnsupportedAnswer);
                    }
                }

                return null;
            });
            if (found is not null)
            {
                return found;
            }

            var next = Read(() => Page(document.RootElement, static _ => 0).NextStart);
            if (next is not { } following)
            {
                break;
            }

            start = following;
        }

        throw new CodeHostException(CodeHostFailures.NotFound);
    }

    private static string PullRequests(string hostKey, string repoKey) => $"{Api}/projects/{Segment(hostKey)}/repos/{Segment(repoKey)}/pull-requests";

    private static string Segment(string value) => Uri.EscapeDataString(value);

    private static string Paging(int start) => $"start={start.ToString(CultureInfo.InvariantCulture)}&limit={PageSize.ToString(CultureInfo.InvariantCulture)}";

    private static bool TryParseVersion(string text, out Version version)
    {
        // "4.4.1", "5.16.0" or "8.9.0-SNAPSHOT": the numbers before any suffix.
        var end = 0;
        while (end < text.Length && (char.IsAsciiDigit(text[end]) || text[end] == '.'))
        {
            end++;
        }

        if (Version.TryParse(text.AsSpan(0, end), out var parsed) && parsed.Major >= 0 && parsed.Minor >= 0)
        {
            version = parsed.Build < 0 ? new Version(parsed.Major, parsed.Minor, 0) : parsed;
            return true;
        }

        version = new Version();
        return false;
    }

    /// <summary>Runs a read of the answer's shape; anything the shape does not allow is an answer this client cannot read (PRD H6), never partial data.</summary>
    private static T Read<T>(Func<T> read)
    {
        try
        {
            return read();
        }
        catch (Exception exception) when (exception is JsonException or InvalidOperationException or KeyNotFoundException or FormatException or ArgumentException)
        {
            throw new CodeHostException(CodeHostFailures.UnsupportedAnswer, exception);
        }
    }

    private static HostPage<T> Page<T>(JsonElement root, Func<JsonElement, T> map)
    {
        var items = new List<T>();
        foreach (var value in root.GetProperty("values").EnumerateArray())
        {
            items.Add(map(value));
        }

        var last = root.GetProperty("isLastPage").GetBoolean();
        int? next = last ? null : root.GetProperty("nextPageStart").GetInt32();
        return new HostPage<T>(items, next);
    }

    private static HostRepository ToRepository(JsonElement value)
    {
        var slug = value.GetProperty("slug").GetString() ?? throw new JsonException("slug");
        var hostKey = value.GetProperty("project").GetProperty("key").GetString() ?? throw new JsonException("project.key");
        var name = value.TryGetProperty("name", out var n) && n.GetString() is { Length: > 0 } text ? text : slug;
        string? clone = null;
        string? web = null;
        if (value.TryGetProperty("links", out var links))
        {
            clone = CloneAddress(links);
            web = SelfAddress(links);
        }

        return new HostRepository(hostKey, slug, name, null, clone, web);
    }

    private static HostPullRequest ToPullRequest(JsonElement value)
    {
        var from = value.GetProperty("fromRef");
        var to = value.GetProperty("toRef");
        var head = HeadOf(from) ?? throw new JsonException("head commit");
        var state = value.GetProperty("state").GetString() switch
        {
            "OPEN" => PullRequestState.Open,
            "MERGED" => PullRequestState.Merged,
            "DECLINED" => PullRequestState.Declined,
            _ => throw new JsonException("state"),
        };

        string? author = null;
        if (value.TryGetProperty("author", out var a) && a.ValueKind == JsonValueKind.Object && a.TryGetProperty("user", out var user))
        {
            author = user.TryGetProperty("displayName", out var d) && d.GetString() is { Length: > 0 } display ? display
                : user.TryGetProperty("name", out var login) ? login.GetString() : null;
        }

        // The repository the source branch lives in (PRD R5); when the host does not say, it stays null and the module treats the pull request as from a fork.
        string? fromRepo = null;
        if (from.TryGetProperty("repository", out var repository) && repository.ValueKind == JsonValueKind.Object
            && repository.TryGetProperty("slug", out var slug) && slug.GetString() is { Length: > 0 } repoSlug
            && repository.TryGetProperty("project", out var project) && project.ValueKind == JsonValueKind.Object
            && project.TryGetProperty("key", out var key) && key.GetString() is { Length: > 0 } projectKey)
        {
            fromRepo = projectKey + "/" + repoSlug;
        }

        string? web = value.TryGetProperty("links", out var links) ? SelfAddress(links) : null;
        var observed = new ObservedPullRequest(
            value.GetProperty("id").GetInt32(),
            value.GetProperty("title").GetString() ?? string.Empty,
            author,
            BranchName(from),
            BranchName(to),
            head,
            fromRepo,
            web,
            Time(value, "createdDate"),
            Time(value, "updatedDate"),
            Draft(value));
        return new HostPullRequest(observed, state);
    }

    // Bitbucket Data Center 8.18 and later say whether a pull request is a draft; older servers have no drafts and no field, which is "unknown", not "no" (PRD R9).
    private static bool? Draft(JsonElement value)
        => value.TryGetProperty("draft", out var draft) && draft.ValueKind is JsonValueKind.True or JsonValueKind.False ? draft.GetBoolean() : null;

    private static DateTimeOffset? Time(JsonElement value, string name)
        => value.TryGetProperty(name, out var t) && t.ValueKind == JsonValueKind.Number ? DateTimeOffset.FromUnixTimeMilliseconds(t.GetInt64()) : null;

    private static string BranchName(JsonElement reference)
    {
        if (reference.TryGetProperty("displayId", out var display) && display.GetString() is { Length: > 0 } name)
        {
            return name;
        }

        const string Heads = "refs/heads/";
        var id = reference.GetProperty("id").GetString() ?? throw new JsonException("ref id");
        return id.StartsWith(Heads, StringComparison.Ordinal) ? id[Heads.Length..] : id;
    }

    // 4.x calls the head of a branch latestChangeset, 5.x and later latestCommit (PRD H6).
    private static string? HeadOf(JsonElement reference)
        => reference.TryGetProperty("latestCommit", out var commit) && commit.ValueKind == JsonValueKind.String ? commit.GetString()
            : reference.TryGetProperty("latestChangeset", out var changeset) && changeset.ValueKind == JsonValueKind.String ? changeset.GetString()
            : null;

    // An address a person will open: only an absolute http or https one is kept, so a value the host sends with another scheme (javascript:, data:) never reaches a link.
    private static string? SelfAddress(JsonElement links)
        => links.TryGetProperty("self", out var self) && self.ValueKind == JsonValueKind.Array && self.GetArrayLength() > 0 && self[0].TryGetProperty("href", out var href)
            && href.GetString() is { } text && Uri.TryCreate(text, UriKind.Absolute, out var uri) && (uri.Scheme == Uri.UriSchemeHttps || uri.Scheme == Uri.UriSchemeHttp)
            ? text
            : null;

    // The clone links of the host name the scheme ("http" for an https address, "ssh"); an address with the user name the host puts in it is cleaned, because an address of a project carries no credentials (PRD P2).
    private static string? CloneAddress(JsonElement links)
    {
        if (!links.TryGetProperty("clone", out var clones) || clones.ValueKind != JsonValueKind.Array)
        {
            return null;
        }

        foreach (var clone in clones.EnumerateArray())
        {
            if (clone.TryGetProperty("name", out var kind) && kind.GetString() is "http" or "https"
                && clone.TryGetProperty("href", out var href) && Uri.TryCreate(href.GetString(), UriKind.Absolute, out var uri) && uri.Scheme == Uri.UriSchemeHttps)
            {
                return new UriBuilder(uri) { UserName = string.Empty, Password = string.Empty }.Uri.AbsoluteUri;
            }
        }

        return null;
    }

    private async Task<JsonDocument> GetAsync(CodeHostConnection connection, string path, string? query, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(connection);
        if (connection.AuthScheme != AuthSchemes.Basic || string.IsNullOrEmpty(connection.Username))
        {
            throw new CodeHostException(CodeHostFailures.Failed);
        }

        var uri = new Uri(connection.BaseUrl.TrimEnd('/') + path + (query is null ? string.Empty : "?" + query), UriKind.Absolute);
        using var request = new HttpRequestMessage(HttpMethod.Get, uri);
        request.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue("application/json"));
        request.Headers.Authorization = new AuthenticationHeaderValue("Basic", Convert.ToBase64String(Encoding.UTF8.GetBytes(connection.Username + ":" + connection.Password)));

        HttpResponseMessage response;
        try
        {
            response = await _http.SendAsync(request, HttpCompletionOption.ResponseContentRead, cancellationToken).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (Eolent.Kernel.Http.OutgoingAddressRefusedException exception)
        {
            // This application refused the address (a private network the operator has not listed, PRD H8): the host was never asked, and the operator has something to configure.
            throw new CodeHostException(CodeHostFailures.Refused, exception);
        }
        catch (Exception exception) when (exception is HttpRequestException or OperationCanceledException or TimeoutException || IsResilience(exception))
        {
            // Nothing answered in time: the network path, the VPN, the host, or an open circuit that keeps calls away from a host that failed (PRD H4, H5).
            throw new CodeHostException(CodeHostFailures.Unreachable, exception);
        }

        using (response)
        {
            var failure = Failure(response.StatusCode);
            if (failure is not null)
            {
                throw new CodeHostException(failure);
            }

            try
            {
                var stream = await response.Content.ReadAsStreamAsync(cancellationToken).ConfigureAwait(false);
                await using (stream.ConfigureAwait(false))
                {
                    return await JsonDocument.ParseAsync(stream, cancellationToken: cancellationToken).ConfigureAwait(false);
                }
            }
            catch (JsonException exception)
            {
                throw new CodeHostException(CodeHostFailures.UnsupportedAnswer, exception);
            }
        }
    }

    private static bool IsResilience(Exception exception)
        => exception.GetType().FullName is "Polly.CircuitBreaker.BrokenCircuitException" or "Polly.Timeout.TimeoutRejectedException";

    private static string? Failure(HttpStatusCode status) => (int)status switch
    {
        >= 200 and < 300 => null,
        401 => CodeHostFailures.Unauthorised,
        403 => CodeHostFailures.Refused,
        404 => CodeHostFailures.NotFound,
        429 => CodeHostFailures.RateLimited,
        _ => CodeHostFailures.Failed,
    };
}
