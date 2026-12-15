using System;
using System.Linq;
using System.Net.Http;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Threading;
using System.Threading.Tasks;
using Branchyard.Environments.Application.Engine;

namespace Branchyard.Environments.Infrastructure.Komodo;

/// <summary>Where Komodo Core is and the API key it accepts.</summary>
/// <param name="Address">The Core's address, for example <c>http://127.0.0.1:9120</c>.</param>
/// <param name="Key">The API key.</param>
/// <param name="Secret">The API key's secret.</param>
public sealed record KomodoConnection(Uri Address, string Key, string Secret);

/// <summary>
/// The parts of Komodo Core's HTTP API (version 2) that Branchyard uses, written by hand from Komodo's public API documentation (the request and type pages of the <c>komodo_client</c> crate and komo.do):
/// no code of Komodo is copied or linked (Komodo is GPL-3.0, this repository Apache-2.0). Every request is <c>POST &lt;address&gt;/&lt;read|write|execute&gt;/&lt;Request&gt;</c> with the request's
/// parameters as the JSON body and the headers <c>X-Api-Key</c> and <c>X-Api-Secret</c>; an error answer is <c>{"error": "...", "trace": [...]}</c>. Only the fields read here are relied on; others are ignored.
/// </summary>
public sealed class KomodoClient
{
    /// <summary>The header of the API key.</summary>
    public const string KeyHeader = "X-Api-Key";

    /// <summary>The header of the API key's secret.</summary>
    public const string SecretHeader = "X-Api-Secret";

    /// <summary>The value of an update's <c>status</c> once it ended (Komodo's <c>UpdateStatus</c>: <c>Queued</c>, <c>InProgress</c>, <c>Complete</c>).</summary>
    public const string UpdateComplete = "Complete";

    private readonly HttpClient _http;

    /// <summary>Creates the client over an HTTP client built by <c>AddEolentHttpClient</c> (time limits, a circuit, no redirects).</summary>
    public KomodoClient(HttpClient http)
    {
        ArgumentNullException.ThrowIfNull(http);
        _http = http;
    }

    /// <summary>Sends one request and returns its answer.</summary>
    /// <param name="connection">Where and as whom.</param>
    /// <param name="kind"><c>read</c>, <c>write</c> or <c>execute</c>.</param>
    /// <param name="request">The request's name, for example <c>DeployStack</c>.</param>
    /// <param name="parameters">The request's parameters.</param>
    /// <param name="cancellationToken">Cancels the call.</param>
    /// <exception cref="EngineException">Komodo could not be reached, refused the request or answered something that is not JSON.</exception>
    public async Task<JsonNode?> CallAsync(KomodoConnection connection, string kind, string request, JsonObject parameters, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(connection);
        ArgumentNullException.ThrowIfNull(parameters);
        var address = new Uri(connection.Address.AbsoluteUri.TrimEnd('/') + "/" + kind + "/" + request);
        using var message = new HttpRequestMessage(HttpMethod.Post, address)
        {
            Content = new StringContent(parameters.ToJsonString(), Encoding.UTF8, "application/json"),
        };
        message.Headers.Add(KeyHeader, connection.Key);
        message.Headers.Add(SecretHeader, connection.Secret);
        HttpResponseMessage response;
        try
        {
            response = await _http.SendAsync(message, cancellationToken).ConfigureAwait(false);
        }
        catch (HttpRequestException failure)
        {
            throw new EngineException("Environments.Engine.Unreachable", $"Komodo did not answer {request}: {failure.Message}", failure);
        }
        catch (TaskCanceledException failure) when (!cancellationToken.IsCancellationRequested)
        {
            throw new EngineException("Environments.Engine.Unreachable", $"Komodo did not answer {request} in time.", failure);
        }

        using (response)
        {
            var body = await response.Content.ReadAsStringAsync(cancellationToken).ConfigureAwait(false);
            if (!response.IsSuccessStatusCode)
            {
                var code = response.StatusCode is System.Net.HttpStatusCode.Unauthorized or System.Net.HttpStatusCode.Forbidden ? "Environments.Engine.Unauthorised" : "Environments.Engine.Refused";
                throw new EngineException(code, $"Komodo refused {request} ({(int)response.StatusCode}): {ErrorText(body)}");
            }

            try
            {
                return body.Length == 0 ? null : JsonNode.Parse(body);
            }
            catch (JsonException failure)
            {
                throw new EngineException("Environments.Engine.UnsupportedAnswer", $"Komodo answered {request} with something that is not JSON.", failure);
            }
        }
    }

    /// <summary>The id of a resource or an update: <c>_id</c> as text or as <c>{"$oid": "..."}</c>, or <c>id</c> (list items).</summary>
    public static string? IdOf(JsonNode? node)
    {
        if (node is not JsonObject item)
        {
            return null;
        }

        var id = item["_id"] ?? item["id"];
        return id switch
        {
            JsonValue value when value.TryGetValue<string>(out var text) => text,
            JsonObject wrapped when wrapped["$oid"] is JsonValue oid && oid.TryGetValue<string>(out var text) => text,
            _ => null,
        };
    }

    /// <summary>The text of a property, or null.</summary>
    public static string? Text(JsonNode? node, string property)
        => node is JsonObject item && item[property] is JsonValue value && value.TryGetValue<string>(out var text) ? text : null;

    /// <summary>A number property, or 0.</summary>
    public static double Number(JsonNode? node, string property)
        => node is JsonObject item && item[property] is JsonValue value && value.TryGetValue<double>(out var number) ? number : 0;

    /// <summary>A boolean property, or null.</summary>
    public static bool? Bool(JsonNode? node, string property)
        => node is JsonObject item && item[property] is JsonValue value && value.TryGetValue<bool>(out var flag) ? flag : null;

    /// <summary>The log of an update, every stage with its output, in order (PRD D2): what the engine said, for diagnosis. The caller redacts and cuts it.</summary>
    public static string? LogOf(JsonNode? update)
    {
        if (update is not JsonObject item || item["logs"] is not JsonArray logs)
        {
            return null;
        }

        var text = new StringBuilder();
        foreach (var log in logs.OfType<JsonObject>())
        {
            text.Append("== ").Append(Text(log, "stage") ?? "step").Append(Bool(log, "success") == false ? " (failed)" : string.Empty).Append(" ==\n");
            foreach (var part in new[] { Text(log, "stdout"), Text(log, "stderr") })
            {
                if (!string.IsNullOrWhiteSpace(part))
                {
                    text.Append(part.TrimEnd()).Append('\n');
                }
            }
        }

        return text.Length == 0 ? null : text.ToString();
    }

    /// <summary>What an update's logs say about a failure: the stages that failed, with their error output, at most <paramref name="maxLength"/> characters.</summary>
    public static string FailureOf(JsonNode? update, int maxLength = 4000)
    {
        var text = new StringBuilder();
        if (update is JsonObject item && item["logs"] is JsonArray logs)
        {
            foreach (var log in logs.OfType<JsonObject>())
            {
                if (Bool(log, "success") == true)
                {
                    continue;
                }

                text.Append(Text(log, "stage") ?? "step").Append(": ");
                var output = Text(log, "stderr");
                text.Append(string.IsNullOrWhiteSpace(output) ? Text(log, "stdout") : output).Append('\n');
            }
        }

        var result = text.Length == 0 ? "Komodo reported a failure without a log." : text.ToString().Trim();
        return result.Length <= maxLength ? result : result[^maxLength..];
    }

    private static string ErrorText(string body)
    {
        try
        {
            if (JsonNode.Parse(body) is JsonObject error)
            {
                var text = Text(error, "error") ?? string.Empty;
                if (error["trace"] is JsonArray trace)
                {
                    text += string.Concat(trace.OfType<JsonValue>().Take(5).Select(static t => t.TryGetValue<string>(out var line) ? " | " + line : string.Empty));
                }

                return Cut(text);
            }
        }
        catch (JsonException)
        {
        }

        return Cut(body);
    }

    private static string Cut(string text) => text.Length <= 1000 ? text : text[..1000];

    /// <summary>The ids of the items of a list answer whose <c>name</c> is <paramref name="name"/>.</summary>
    internal static string? FindByName(JsonNode? list, string name)
        => list is JsonArray items ? items.OfType<JsonObject>().Where(i => Text(i, "name") == name).Select(IdOf).FirstOrDefault(static id => id is not null) : null;

    /// <summary>The first item of a list answer whose <c>name</c> is <paramref name="name"/>.</summary>
    internal static JsonObject? ItemByName(JsonNode? list, string name)
        => list is JsonArray items ? items.OfType<JsonObject>().FirstOrDefault(i => Text(i, "name") == name) : null;

    /// <summary>A list query by names (Komodo's <c>ResourceQuery</c>).</summary>
    internal static JsonObject NamesQuery(string name) => new() { ["query"] = new JsonObject { ["names"] = new JsonArray(name) } };
}
