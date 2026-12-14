using System;
using System.Collections.Generic;
using System.Linq;
using System.Security.Cryptography;
using System.Text.Json;
using Eolent.Kernel.Settings;

namespace Branchyard.Environments.Application;

/// <summary>The secret column of the environment (ADR 0026): its generated secrets, one protected JSON object per row, never returned by the API (PRD D5).</summary>
public static class EnvironmentSecretColumns
{
    /// <summary>The column of the generated secrets.</summary>
    public static readonly SecretColumn Generated = new("environments", "Environment", "ProtectedSecret", "environments_environments", "Id", true);
}

/// <summary>Protects and reveals the generated secrets of an environment; replaced in tests.</summary>
public interface IEnvironmentSecrets
{
    /// <summary>The protected text of <paramref name="values"/> for the environment <paramref name="environmentId"/>.</summary>
    string Protect(Guid environmentId, IReadOnlyDictionary<string, string> values);

    /// <summary>The values, or null when the text cannot be read (its key is gone).</summary>
    IReadOnlyDictionary<string, string>? Reveal(Guid environmentId, string protectedText);
}

/// <summary>The platform's secret mechanism as <see cref="IEnvironmentSecrets"/>.</summary>
public sealed class RecordEnvironmentSecrets : IEnvironmentSecrets
{
    private readonly RecordSecret _secrets;

    /// <summary>Creates the helper.</summary>
    public RecordEnvironmentSecrets(RecordSecret secrets)
    {
        ArgumentNullException.ThrowIfNull(secrets);
        _secrets = secrets;
    }

    /// <inheritdoc />
    public string Protect(Guid environmentId, IReadOnlyDictionary<string, string> values)
        => _secrets.Protect(EnvironmentSecretColumns.Generated, environmentId, JsonSerializer.Serialize(values));

    /// <inheritdoc />
    public IReadOnlyDictionary<string, string>? Reveal(Guid environmentId, string protectedText)
    {
        var text = _secrets.Reveal(EnvironmentSecretColumns.Generated, environmentId, protectedText);
        return text is null ? null : JsonSerializer.Deserialize<Dictionary<string, string>>(text);
    }
}

/// <summary>Generated secrets and their redaction (PRD D5).</summary>
public static class GeneratedSecrets
{
    private const string Alphabet = "ABCDEFGHIJKLMNOPQRSTUVWXYZabcdefghijklmnopqrstuvwxyz0123456789";

    /// <summary>A new secret: 32 letters and digits, so percent-encoding, JSON and shell escaping leave it as it is (ERD section 7).</summary>
    public static string New() => RandomNumberGenerator.GetString(Alphabet, 32);

    /// <summary>A new password for an environment's database login: a prefix that satisfies the server's complexity rule (upper case, lower case and a digit) and then a generated secret, so it is still letters and digits only.</summary>
    public static string NewDatabasePassword() => "Aa1" + New();

    /// <summary>What the stored copy of a rendering shows instead of the value of the secret <paramref name="name"/>.</summary>
    public static string Placeholder(string name) => "[secret:" + name + "]";

    /// <summary>
    /// Replaces every value of <paramref name="secrets"/> in <paramref name="text"/> by its placeholder, as it is and base64 and hex encoded (ERD section 7), then cuts the result to <paramref name="maxLength"/> from its end:
    /// redaction first, then the cut, so a cut can never leave half a value behind.
    /// </summary>
    public static string Redact(string text, IReadOnlyDictionary<string, string> secrets, int maxLength)
    {
        ArgumentNullException.ThrowIfNull(text);
        ArgumentNullException.ThrowIfNull(secrets);
        foreach (var (name, value) in secrets.OrderByDescending(static s => s.Value.Length))
        {
            if (value.Length == 0)
            {
                continue;
            }

            var bytes = System.Text.Encoding.UTF8.GetBytes(value);
            foreach (var form in new[] { value, Convert.ToBase64String(bytes), Convert.ToBase64String(bytes).TrimEnd('='), Convert.ToHexStringLower(bytes), Convert.ToHexString(bytes) })
            {
                text = text.Replace(form, Placeholder(name), StringComparison.Ordinal);
            }
        }

        return text.Length <= maxLength ? text : text[^maxLength..];
    }
}
