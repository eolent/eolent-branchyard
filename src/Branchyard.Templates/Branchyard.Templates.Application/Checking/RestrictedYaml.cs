using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using YamlDotNet.Core;
using YamlDotNet.Core.Events;

namespace Branchyard.Templates.Application.Checking;

/// <summary>One finding of the checker: where it is, a stable code and a message for the person (PRD V1: every error, each with its path).</summary>
/// <param name="Path">The path of the setting, for example <c>components.api.after</c>; empty for the whole text.</param>
/// <param name="Code">A stable code such as <c>Templates.Checker.UnknownSetting</c>.</param>
/// <param name="Message">What is wrong, in English.</param>
public sealed record CheckError(string Path, string Code, string Message);

/// <summary>A node of the restricted YAML tree: a map, a list or text (PRD C10: nothing else exists).</summary>
internal abstract record YamlNode(string Path);

/// <summary>A plain, quoted or block value. It is always text, never a number or a boolean.</summary>
internal sealed record YamlText(string Path, string Value) : YamlNode(Path);

/// <summary>A list of nodes.</summary>
internal sealed record YamlList(string Path, IReadOnlyList<YamlNode> Items) : YamlNode(Path);

/// <summary>A map in the order the keys were written; a key is never repeated.</summary>
internal sealed record YamlMap(string Path, IReadOnlyList<KeyValuePair<string, YamlNode>> Entries) : YamlNode(Path)
{
    /// <summary>The value of <paramref name="key"/>, or null.</summary>
    public YamlNode? Get(string key)
    {
        foreach (var e in Entries)
        {
            if (string.Equals(e.Key, key, StringComparison.Ordinal))
            {
                return e.Value;
            }
        }

        return null;
    }
}

/// <summary>
/// Reads the text of a template as restricted YAML (PRD C10): maps, lists and text only; no anchors, aliases, tags,
/// merge keys or repeated keys; one document; at most <see cref="MaxCharacters"/> characters (Unicode characters, not
/// bytes) and <see cref="MaxDepth"/> levels. It reads the parser's events, so nothing is resolved or converted:
/// every scalar stays the text that was written (<c>no</c>, <c>1.0</c> and <c>0123</c> included).
/// </summary>
internal static class RestrictedYaml
{
    /// <summary>The longest text, in Unicode characters.</summary>
    public const int MaxCharacters = 65_000;

    /// <summary>The deepest nesting of maps and lists.</summary>
    public const int MaxDepth = 12;

    /// <summary>Reads <paramref name="text"/>; the root is null when it could not be read, and <paramref name="errors"/> says why.</summary>
    public static YamlNode? Read(string text, List<CheckError> errors)
    {
        if (CountCharacters(text) > MaxCharacters)
        {
            errors.Add(new CheckError("", "Templates.Checker.TooLong", $"The text is longer than {MaxCharacters:N0} characters."));
            return null;
        }

        try
        {
            using var reader = new StringReader(text);
            var parser = new Parser(reader);
            parser.Consume<StreamStart>();
            if (parser.Accept<StreamEnd>(out _))
            {
                errors.Add(new CheckError("", "Templates.Checker.Empty", "The text is empty."));
                return null;
            }

            parser.Consume<DocumentStart>();
            var failed = false;
            var root = ReadNode(parser, "", 1, errors, ref failed);
            parser.Consume<DocumentEnd>();
            if (!parser.Accept<StreamEnd>(out _))
            {
                errors.Add(new CheckError("", "Templates.Checker.MoreThanOneDocument", "The text holds more than one YAML document."));
                failed = true;
            }

            if (failed)
            {
                return null;
            }

            if (root is not YamlMap)
            {
                errors.Add(new CheckError("", "Templates.Checker.NotAMap", "The text must be a map of settings."));
                return null;
            }

            return root;
        }
        catch (YamlException e)
        {
            var line = e.Start.Line;
            errors.Add(new CheckError("", "Templates.Checker.Syntax", $"The text is not valid YAML (line {line.ToString(CultureInfo.InvariantCulture)}): {e.Message}"));
            return null;
        }
        catch (InvalidOperationException e) when (e.Source == "YamlDotNet")
        {
            // The scanner of the library throws this for some malformed text instead of a YamlException.
            errors.Add(new CheckError("", "Templates.Checker.Syntax", "The text is not valid YAML."));
            return null;
        }
    }

    private static int CountCharacters(string text)
    {
        var count = 0;
        for (var i = 0; i < text.Length; i++)
        {
            if (char.IsHighSurrogate(text[i]) && i + 1 < text.Length && char.IsLowSurrogate(text[i + 1]))
            {
                i++;
            }

            count++;
        }

        return count;
    }

    private static YamlNode ReadNode(Parser parser, string path, int depth, List<CheckError> errors, ref bool failed)
    {
        var current = parser.Current;
        switch (current)
        {
            case AnchorAlias:
                parser.MoveNext();
                Refuse(errors, path, "Templates.Checker.Alias", "An alias (*name) is not allowed.", ref failed);
                return new YamlText(path, "");

            case Scalar scalar:
                parser.MoveNext();
                RefuseAnchorAndTag(scalar.Anchor, scalar.Tag, path, errors, ref failed);
                return new YamlText(path, scalar.Value);

            case SequenceStart sequence:
                parser.MoveNext();
                RefuseAnchorAndTag(sequence.Anchor, sequence.Tag, path, errors, ref failed);
                return ReadList(parser, path, depth, errors, ref failed);

            case MappingStart mapping:
                parser.MoveNext();
                RefuseAnchorAndTag(mapping.Anchor, mapping.Tag, path, errors, ref failed);
                return ReadMap(parser, path, depth, errors, ref failed);

            default:
                throw new YamlException($"Unexpected {current?.GetType().Name}.");
        }
    }

    private static void RefuseAnchorAndTag(AnchorName anchor, TagName tag, string path, List<CheckError> errors, ref bool failed)
    {
        if (!anchor.IsEmpty)
        {
            Refuse(errors, path, "Templates.Checker.Anchor", "An anchor (&name) is not allowed.", ref failed);
        }

        if (!tag.IsEmpty)
        {
            Refuse(errors, path, "Templates.Checker.Tag", "A tag (!name) is not allowed.", ref failed);
        }
    }

    private static void Refuse(List<CheckError> errors, string path, string code, string message, ref bool failed)
    {
        errors.Add(new CheckError(path, code, message));
        failed = true;
    }

    private static YamlList ReadList(Parser parser, string path, int depth, List<CheckError> errors, ref bool failed)
    {
        var items = new List<YamlNode>();
        if (depth > MaxDepth)
        {
            Refuse(errors, path, "Templates.Checker.TooDeep", $"The text is nested deeper than {MaxDepth} levels.", ref failed);
            Skip(parser, 1);
            return new YamlList(path, items);
        }

        while (!parser.TryConsume<SequenceEnd>(out _))
        {
            items.Add(ReadNode(parser, $"{path}[{items.Count.ToString(CultureInfo.InvariantCulture)}]", depth + 1, errors, ref failed));
        }

        return new YamlList(path, items);
    }

    private static YamlMap ReadMap(Parser parser, string path, int depth, List<CheckError> errors, ref bool failed)
    {
        var entries = new List<KeyValuePair<string, YamlNode>>();
        var seen = new HashSet<string>(StringComparer.Ordinal);
        if (depth > MaxDepth)
        {
            Refuse(errors, path, "Templates.Checker.TooDeep", $"The text is nested deeper than {MaxDepth} levels.", ref failed);
            Skip(parser, 1);
            return new YamlMap(path, entries);
        }

        while (!parser.TryConsume<MappingEnd>(out _))
        {
            string key;
            if (parser.Current is Scalar keyScalar)
            {
                parser.MoveNext();
                key = keyScalar.Value;
                var keyPath = Join(path, key);
                RefuseAnchorAndTag(keyScalar.Anchor, keyScalar.Tag, keyPath, errors, ref failed);
                if (keyScalar.Style == YamlDotNet.Core.ScalarStyle.Plain && key == "<<")
                {
                    Refuse(errors, keyPath, "Templates.Checker.MergeKey", "A merge key (<<) is not allowed.", ref failed);
                }
            }
            else
            {
                if (parser.Current is AnchorAlias)
                {
                    Refuse(errors, path, "Templates.Checker.Alias", "An alias (*name) is not allowed.", ref failed);
                }
                else
                {
                    Refuse(errors, path, "Templates.Checker.KeyNotText", "A key must be text.", ref failed);
                }

                SkipNode(parser);
                SkipNode(parser);
                continue;
            }

            var childPath = Join(path, key);
            var value = ReadNode(parser, childPath, depth + 1, errors, ref failed);
            if (!seen.Add(key))
            {
                Refuse(errors, childPath, "Templates.Checker.RepeatedKey", $"The key '{key}' is written twice.", ref failed);
                continue;
            }

            entries.Add(new KeyValuePair<string, YamlNode>(key, value));
        }

        return new YamlMap(path, entries);
    }

    private static string Join(string path, string key) => path.Length == 0 ? key : $"{path}.{key}";

    /// <summary>Skips events until <paramref name="open"/> containers that were opened are closed again.</summary>
    private static void Skip(Parser parser, int open)
    {
        while (open > 0)
        {
            switch (parser.Current)
            {
                case SequenceStart or MappingStart:
                    open++;
                    break;
                case SequenceEnd or MappingEnd:
                    open--;
                    break;
            }

            parser.MoveNext();
        }
    }

    private static void SkipNode(Parser parser)
    {
        if (parser.Current is SequenceStart or MappingStart)
        {
            parser.MoveNext();
            Skip(parser, 1);
        }
        else
        {
            parser.MoveNext();
        }
    }
}
