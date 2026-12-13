using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text.Json;
using Eolent.Kernel.AspNetCore;
using Eolent.Kernel.Errors;

namespace Branchyard.Templates.Api;

/// <summary>What the endpoints of the entities share: reading a JSON Merge Patch and the cursor of a list.</summary>
internal static class EndpointSupport
{
    /// <summary>An id that is not a UUID names nothing, like an id of another tenant: the same 404.</summary>
    internal static Guid ParseId(string text) => Guid.TryParse(text, out var id) ? id : throw EolentException.NotFound();

    /// <summary>The body of a change as a JSON object.</summary>
    internal static async System.Threading.Tasks.Task<JsonElement> ReadPatchAsync(Microsoft.AspNetCore.Http.HttpContext context)
    {
        var patch = await JsonSerializer.DeserializeAsync<JsonElement>(context.Request.Body, cancellationToken: context.RequestAborted).ConfigureAwait(false);
        return patch.ValueKind == JsonValueKind.Object ? patch : throw new EolentValidationException([new ValidationItem("Eolent.Validation.Malformed")]);
    }

    /// <summary>A text property of a patch: absent leaves it alone, null is recorded in <paramref name="cleared"/>, another type is invalid.</summary>
    internal static string? ReadText(JsonElement patch, string name, HashSet<string> cleared)
    {
        if (!patch.TryGetProperty(name, out var value))
        {
            return null;
        }

        if (value.ValueKind == JsonValueKind.Null)
        {
            cleared.Add(name);
            return null;
        }

        return value.ValueKind == JsonValueKind.String ? value.GetString() : throw new EolentValidationException([ValidationItem.Invalid("/" + name)]);
    }

    /// <summary>A list of texts in a patch: absent leaves it alone, null is recorded in <paramref name="cleared"/>, anything but an array of strings is invalid.</summary>
    internal static IReadOnlyList<string>? ReadTextList(JsonElement patch, string name, HashSet<string> cleared)
    {
        if (!patch.TryGetProperty(name, out var value))
        {
            return null;
        }

        if (value.ValueKind == JsonValueKind.Null)
        {
            cleared.Add(name);
            return null;
        }

        if (value.ValueKind != JsonValueKind.Array || value.EnumerateArray().Any(static e => e.ValueKind != JsonValueKind.String))
        {
            throw new EolentValidationException([ValidationItem.Invalid("/" + name)]);
        }

        return [.. value.EnumerateArray().Select(static e => e.GetString()!)];
    }

    /// <summary>A boolean property of a patch.</summary>
    internal static bool? ReadBool(JsonElement patch, string name, HashSet<string> cleared)
    {
        if (!patch.TryGetProperty(name, out var value))
        {
            return null;
        }

        return value.ValueKind switch
        {
            JsonValueKind.Null => Cleared(cleared, name),
            JsonValueKind.True => true,
            JsonValueKind.False => false,
            _ => throw new EolentValidationException([ValidationItem.Invalid("/" + name)]),
        };
    }

    /// <summary>Decodes the cursor of a list into the position it holds.</summary>
    internal static Application.TemplatePosition? DecodePosition(ListCursorCodec codec, string purpose, ListRequest request)
    {
        if (request.Cursor is null)
        {
            return null;
        }

        var position = codec.Decode(purpose, request, request.Cursor);
        if (position is null || position.Count != 2 || !Guid.TryParse(position[1], out var id)
            || !DateTimeOffset.TryParse(position[0], CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal | DateTimeStyles.AdjustToUniversal, out var at))
        {
            throw new EolentValidationException([ValidationItem.InvalidParameter("cursor")]);
        }

        return new Application.TemplatePosition(at, id);
    }

    /// <summary>Encodes the position of the last item of a page.</summary>
    internal static string EncodePosition(ListCursorCodec codec, string purpose, ListRequest request, DateTimeOffset sortKey, Guid id)
        => codec.Encode(purpose, request, [sortKey.UtcDateTime.ToString("O", CultureInfo.InvariantCulture), id.ToString()]);

    /// <summary>Refuses a sort other than the one the list supports.</summary>
    internal static void RequireSort(ListRequest request, string property)
    {
        var sort = request.Sort[0];
        if (request.Sort.Count > 1 || sort.Property != property || !sort.Descending)
        {
            throw new EolentValidationException([ValidationItem.InvalidParameter("sort")]);
        }
    }

    private static bool? Cleared(HashSet<string> cleared, string name)
    {
        cleared.Add(name);
        return null;
    }
}
