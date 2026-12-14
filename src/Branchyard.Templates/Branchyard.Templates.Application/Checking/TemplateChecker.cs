using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text.RegularExpressions;

namespace Branchyard.Templates.Application.Checking;

/// <summary>
/// Checks the text of a template version (PRD C1 to C8 and C10): it reads the text as restricted YAML, checks every
/// rule and returns <b>every</b> error with the path of its setting, and the normalised definition when there are none.
/// The rules that need another module (C3, the repository resolves) or the template's pool (C9, other templates'
/// names) are not here: the use case runs them at publish.
/// </summary>
public static partial class TemplateChecker
{
    /// <summary>Checks <paramref name="text"/>.</summary>
    /// <param name="text">The exact text as written.</param>
    /// <param name="hostNameCount">How many host names the template's pool holds; an exposed component needs at least one (C9).</param>
    /// <param name="limits">The installation's limits (C7); the defaults when null.</param>
    public static CheckResult Check(string text, int hostNameCount, CheckerLimits? limits = null)
    {
        ArgumentNullException.ThrowIfNull(text);
        limits ??= new CheckerLimits();
        var errors = new List<CheckError>();
        var root = RestrictedYaml.Read(text, errors) as YamlMap;
        if (root is null)
        {
            return new CheckResult(errors, null);
        }

        var checker = new Run(errors, limits, hostNameCount);
        var definition = checker.Check(root);
        return errors.Count == 0 ? new CheckResult(errors, definition) : new CheckResult(errors, null);
    }

    /// <summary>Whether <paramref name="name"/> is a component name: lower-case letters and digits with single hyphens inside, at most 30 characters (PRD C1).</summary>
    public static bool IsComponentName(string? name) =>
        name is not null && name.Length is >= 1 and <= TemplateLanguage.ComponentNameLength && ComponentNamePattern().IsMatch(name);

    [GeneratedRegex("^[a-z0-9]+(-[a-z0-9]+)*\\z", RegexOptions.CultureInvariant)]
    private static partial Regex ComponentNamePattern();

    [GeneratedRegex(@"^([1-9][0-9]*)([mg])\z", RegexOptions.CultureInvariant)]
    private static partial Regex MemoryPattern();

    [GeneratedRegex(@"^(0|[1-9][0-9]*)(\.[0-9]{1,2})?\z", RegexOptions.CultureInvariant)]
    private static partial Regex CpuPattern();

    [GeneratedRegex(@"^[^/\s]+/[^/\s]+\z", RegexOptions.CultureInvariant)]
    private static partial Regex ProjectKeyPattern();

    // Letters, digits and '_', not starting with a digit, with single dots inside: .NET reads ConnectionStrings__Main.Db as
    // ConnectionStrings:Main.Db, and the container engine passes such a name as it is.
    [GeneratedRegex(@"^[A-Za-z_][A-Za-z0-9_]*(\.[A-Za-z0-9_]+)*\z", RegexOptions.CultureInvariant)]
    private static partial Regex EnvironmentNamePattern();

    [GeneratedRegex(@"^[A-Za-z0-9_][A-Za-z0-9_.-]{0,127}\z", RegexOptions.CultureInvariant)]
    private static partial Regex ImageTagPattern();

    [GeneratedRegex(@"^sha256:[0-9a-f]{64}\z", RegexOptions.CultureInvariant)]
    private static partial Regex ImageDigestPattern();

    [GeneratedRegex(@"^[A-Za-z0-9_]+\z", RegexOptions.CultureInvariant)]
    private static partial Regex DatabaseNamePattern();

    [GeneratedRegex(@"^[a-z][a-z0-9_]*\z", RegexOptions.CultureInvariant)]
    private static partial Regex SecretNamePattern();

    [GeneratedRegex(@"\{\{(.*?)\}\}", RegexOptions.CultureInvariant | RegexOptions.Singleline)]
    private static partial Regex PlaceholderPattern();

    private sealed class Run(List<CheckError> errors, CheckerLimits limits, int hostNameCount)
    {
        private sealed record Draft(
            string Name,
            string Path,
            string? Kind,
            string? ProjectKey,
            string? Image,
            string? Dockerfile,
            string? BuildContext,
            string? Command,
            int? Port,
            bool Expose,
            bool Once,
            int MemoryMb,
            decimal Cpu,
            List<EnvironmentSetting> Environment,
            List<string> After);

        private string _engine = DatabaseEngines.None;
        private string? _databaseName;

        public TemplateDefinition? Check(YamlMap root)
        {
            Unknown(root, TemplateLanguage.TopLevel);
            ReadName(root);
            ReadHostNames(root);
            ReadDatabase(root);
            var ordered = CrossChecks(ReadComponents(root) ?? []);
            if (errors.Count > 0 || ordered is null)
            {
                return null;
            }

            var components = ordered
                .Select((d, i) => new ComponentDefinition(
                    d.Name, i, d.Kind!, d.ProjectKey, d.Image, d.Dockerfile, d.BuildContext, d.Command, d.Port, d.Expose, d.Once,
                    d.MemoryMb, d.Cpu, d.Environment, d.After))
                .ToList();
            return new TemplateDefinition(_engine, _databaseName, components);
        }

        private void Add(string path, string code, string message) => errors.Add(new CheckError(path, code, message));

        private void Unknown(YamlMap map, IReadOnlyList<string> known)
        {
            foreach (var entry in map.Entries)
            {
                if (!known.Contains(entry.Key, StringComparer.Ordinal))
                {
                    Add(entry.Value.Path, "Templates.Checker.UnknownSetting", $"'{entry.Key}' is not a setting of the template language. Known settings: {string.Join(", ", known)}.");
                }
            }
        }

        private YamlText? Text(YamlNode? node, string path, string what)
        {
            if (node is YamlText t)
            {
                return t;
            }

            if (node is not null)
            {
                Add(path, "Templates.Checker.NotText", $"{what} must be text.");
            }

            return null;
        }

        private void ReadName(YamlMap root)
        {
            var node = root.Get("name");
            if (node is null)
            {
                return;
            }

            var name = Text(node, "name", "The name");
            if (name is not null && (name.Value.Trim().Length == 0 || name.Value.Length > 100))
            {
                Add("name", "Templates.Checker.NameLength", "The name is 1 to 100 characters.");
            }
        }

        private void ReadHostNames(YamlMap root)
        {
            var node = root.Get("hostNames");
            if (node is null)
            {
                return;
            }

            if (node is not YamlList list)
            {
                Add("hostNames", "Templates.Checker.NotAList", "hostNames must be a list.");
                return;
            }

            if (list.Items.Count > TemplateLimits.HostNames)
            {
                Add("hostNames", "Templates.Checker.TooMany", $"A pool has at most {TemplateLimits.HostNames} names.");
            }

            var seen = new HashSet<string>(StringComparer.Ordinal);
            foreach (var item in list.Items)
            {
                if (item is not YamlText t)
                {
                    Add(item.Path, "Templates.Checker.NotText", "A host name must be text.");
                }
                else if (!TemplateLimits.IsHostName(t.Value))
                {
                    Add(item.Path, "Templates.Checker.HostName", "A host name is lower-case letters and digits, at most 20.");
                }
                else if (!seen.Add(t.Value))
                {
                    Add(item.Path, "Templates.Checker.HostNameRepeated", $"The host name '{t.Value}' is listed twice.");
                }
            }
        }

        private void ReadDatabase(YamlMap root)
        {
            var node = root.Get("database");
            if (node is null)
            {
                Add("database", "Templates.Checker.DatabaseRequired", "database is required: write 'none' or an engine and a name.");
                return;
            }

            if (node is YamlText scalar)
            {
                if (scalar.Value == DatabaseEngines.None)
                {
                    return;
                }

                Add("database", "Templates.Checker.DatabaseEngine", $"database as text can only be 'none'. Engines: {string.Join(", ", DatabaseEngines.All)}.");
                return;
            }

            if (node is not YamlMap map)
            {
                Add("database", "Templates.Checker.NotAMap", "database must be 'none' or a map of engine and name.");
                return;
            }

            Unknown(map, TemplateLanguage.Database);
            var engine = Text(map.Get("engine"), "database.engine", "The engine");
            var name = Text(map.Get("name"), "database.name", "The database name");
            if (engine is null)
            {
                if (map.Get("engine") is null)
                {
                    Add("database.engine", "Templates.Checker.DatabaseEngine", $"database.engine is required. Engines: {string.Join(", ", DatabaseEngines.All)}.");
                }

                return;
            }

            if (!DatabaseEngines.All.Contains(engine.Value, StringComparer.Ordinal))
            {
                Add("database.engine", "Templates.Checker.DatabaseEngine", $"'{engine.Value}' is not an engine the product supports. Engines: {string.Join(", ", DatabaseEngines.All)}.");
                return;
            }

            _engine = engine.Value;
            if (_engine == DatabaseEngines.None)
            {
                if (name is not null)
                {
                    Add("database.name", "Templates.Checker.DatabaseNameNotAllowed", "A database of 'none' has no name.");
                }

                return;
            }

            if (name is null)
            {
                if (map.Get("name") is null)
                {
                    Add("database.name", "Templates.Checker.DatabaseNameRequired", "database.name is required and must contain {{env}}.");
                }

                return;
            }

            if (name.Value.Length is 0 or > TemplateLanguage.DatabaseNameLength)
            {
                Add("database.name", "Templates.Checker.DatabaseNameLength", $"The database name is 1 to {TemplateLanguage.DatabaseNameLength} characters.");
            }
            else if (!name.Value.Contains("{{env}}", StringComparison.Ordinal))
            {
                Add("database.name", "Templates.Checker.DatabaseNameEnv", "The database name must contain {{env}}, so two environments never share a database.");
            }
            else if (name.Value.Replace("{{env}}", "", StringComparison.Ordinal).Contains("{{", StringComparison.Ordinal)
                || name.Value.Replace("{{env}}", "", StringComparison.Ordinal).Contains("}}", StringComparison.Ordinal))
            {
                Add("database.name", "Templates.Checker.Placeholder", "Only {{env}} can be used in a database name.");
            }
            else if (!DatabaseNamePattern().IsMatch(name.Value.Replace("{{env}}", "e", StringComparison.Ordinal)))
            {
                Add("database.name", "Templates.Checker.DatabaseNameCharacters", "A database name has letters, digits and '_' only, around {{env}}.");
            }
            else
            {
                _databaseName = name.Value;
            }
        }

        private List<Draft>? ReadComponents(YamlMap root)
        {
            var node = root.Get("components");
            if (node is null)
            {
                Add("components", "Templates.Checker.ComponentsRequired", "components is required: a map with at least one component.");
                return null;
            }

            if (node is not YamlMap map)
            {
                Add("components", "Templates.Checker.NotAMap", "components must be a map of component names.");
                return null;
            }

            if (map.Entries.Count == 0)
            {
                Add("components", "Templates.Checker.ComponentsRequired", "components needs at least one component.");
                return null;
            }

            if (map.Entries.Count > TemplateLanguage.MaxComponents)
            {
                Add("components", "Templates.Checker.TooMany", $"A version has at most {TemplateLanguage.MaxComponents} components.");
            }

            var drafts = new List<Draft>();
            foreach (var entry in map.Entries)
            {
                if (!IsComponentName(entry.Key))
                {
                    Add(entry.Value.Path, "Templates.Checker.ComponentName",
                        $"'{entry.Key}' is not a component name: lower-case letters and digits with single hyphens inside, at most {TemplateLanguage.ComponentNameLength} characters.");
                }

                if (entry.Value is not YamlMap body)
                {
                    Add(entry.Value.Path, "Templates.Checker.NotAMap", $"The component '{entry.Key}' must be a map of settings.");
                    continue;
                }

                drafts.Add(ReadComponent(entry.Key, body));
            }

            return drafts;
        }

        private Draft ReadComponent(string name, YamlMap body)
        {
            var path = body.Path;
            Unknown(body, TemplateLanguage.Component);
            var once = Flag(body, "once");
            var expose = Flag(body, "expose");

            string? projectKey = null;
            var project = Text(body.Get("project"), $"{path}.project", "project");
            if (project is not null)
            {
                if (project.Value.Length > TemplateLanguage.ProjectKeyLength || !ProjectKeyPattern().IsMatch(project.Value)
                    || project.Value.Split('/').Any(static part => part is "." or ".."))
                {
                    Add($"{path}.project", "Templates.Checker.ProjectKey", "project is '<host key>/<repository key>', for example acme/shop-api.");
                }
                else
                {
                    projectKey = project.Value;
                }
            }

            string? image = null;
            var imageNode = Text(body.Get("image"), $"{path}.image", "image");
            if (imageNode is not null)
            {
                var problem = ImageProblem(imageNode.Value);
                if (problem is null)
                {
                    image = imageNode.Value;
                }
                else
                {
                    Add($"{path}.image", "Templates.Checker.Image", problem);
                }
            }

            string? kind = null;
            if (body.Get("project") is not null && body.Get("image") is not null)
            {
                Add(path, "Templates.Checker.BuildOrImage", $"The component '{name}' has both project and image: it is built or started from an image, not both.");
            }
            else if (body.Get("project") is null && body.Get("image") is null)
            {
                Add(path, "Templates.Checker.BuildOrImage", $"The component '{name}' needs project (built from a repository) or image.");
            }
            else
            {
                kind = body.Get("project") is not null ? ComponentKinds.Build : ComponentKinds.Image;
            }

            var dockerfile = RepoPath(body, "dockerfile", kind);
            var context = RepoPath(body, "context", kind);
            string? command = null;
            var commandNode = Text(body.Get("command"), $"{path}.command", "command");
            if (commandNode is not null)
            {
                if (commandNode.Value.Length is 0 or > TemplateLanguage.CommandLength)
                {
                    Add($"{path}.command", "Templates.Checker.Length", $"command is 1 to {TemplateLanguage.CommandLength} characters.");
                }
                else
                {
                    command = commandNode.Value;
                }
            }

            int? port = null;
            var portNode = Text(body.Get("port"), $"{path}.port", "port");
            if (portNode is not null)
            {
                if (int.TryParse(portNode.Value, NumberStyles.None, CultureInfo.InvariantCulture, out var p) && p is >= 1 and <= 65535 && portNode.Value == p.ToString(CultureInfo.InvariantCulture))
                {
                    port = p;
                }
                else
                {
                    Add($"{path}.port", "Templates.Checker.Port", "port is a whole number from 1 to 65535.");
                }
            }

            var memory = limits.DefaultMemoryMb;
            var memoryNode = Text(body.Get("memory"), $"{path}.memory", "memory");
            if (memoryNode is not null)
            {
                var m = MemoryPattern().Match(memoryNode.Value);
                if (!m.Success || !long.TryParse(m.Groups[1].Value, NumberStyles.None, CultureInfo.InvariantCulture, out var amount))
                {
                    Add($"{path}.memory", "Templates.Checker.Memory", "memory is a whole number with m or g, for example 512m or 1g.");
                }
                else
                {
                    var factor = m.Groups[2].Value == "g" ? 1024L : 1L;
                    if (amount > limits.MaxMemoryMb / factor)
                    {
                        Add($"{path}.memory", "Templates.Checker.MemoryCeiling", $"memory is above the installation's ceiling of {limits.MaxMemoryMb} MB.");
                    }
                    else
                    {
                        memory = (int)(amount * factor);
                    }
                }
            }

            var cpu = limits.DefaultCpu;
            var cpuNode = Text(body.Get("cpu"), $"{path}.cpu", "cpu");
            if (cpuNode is not null)
            {
                if (!CpuPattern().IsMatch(cpuNode.Value)
                    || !decimal.TryParse(cpuNode.Value, NumberStyles.AllowDecimalPoint, CultureInfo.InvariantCulture, out var c)
                    || c <= 0)
                {
                    Add($"{path}.cpu", "Templates.Checker.Cpu", "cpu is a positive number with at most two decimals, for example 0.5.");
                }
                else if (c > limits.MaxCpu)
                {
                    Add($"{path}.cpu", "Templates.Checker.CpuCeiling", $"cpu is above the installation's ceiling of {limits.MaxCpu.ToString(CultureInfo.InvariantCulture)} CPUs.");
                }
                else
                {
                    cpu = c;
                }
            }

            var after = ReadAfter(body);
            var environment = ReadEnvironment(body);
            if (expose is true && port is null)
            {
                Add($"{path}.port", "Templates.Checker.PortRequired", "An exposed component needs a port.");
            }

            return new Draft(name, path, kind, projectKey, image, dockerfile, context, command, port, expose ?? false, once ?? false, memory, cpu, environment, after);
        }

        private bool? Flag(YamlMap body, string key)
        {
            var node = Text(body.Get(key), $"{body.Path}.{key}", key);
            if (node is null)
            {
                return null;
            }

            if (node.Value is "true" or "false")
            {
                return node.Value == "true";
            }

            Add($"{body.Path}.{key}", "Templates.Checker.Boolean", $"{key} is true or false.");
            return null;
        }

        private static string? ImageProblem(string image)
        {
            if (image.Length is 0 or > TemplateLanguage.PathLength || image.Any(char.IsWhiteSpace))
            {
                return $"image is 1 to {TemplateLanguage.PathLength} characters with no spaces.";
            }

            var at = image.IndexOf('@', StringComparison.Ordinal);
            if (at >= 0)
            {
                return at > 0 && ImageDigestPattern().IsMatch(image[(at + 1)..]) ? null : "An image digest is @sha256: and 64 hexadecimal characters.";
            }

            var slash = image.LastIndexOf('/');
            var colon = image.LastIndexOf(':');
            if (colon <= slash || colon == image.Length - 1)
            {
                return "An image needs an explicit tag or digest, for example nginx:1.27.";
            }

            var tag = image[(colon + 1)..];
            if (string.Equals(tag, "latest", StringComparison.OrdinalIgnoreCase))
            {
                return "The tag 'latest' is not allowed: it names a different image from one day to the next.";
            }

            return ImageTagPattern().IsMatch(tag) ? null : "The image tag has letters, digits, '_', '.' and '-' only.";
        }

        private string? RepoPath(YamlMap body, string key, string? kind)
        {
            var node = Text(body.Get(key), $"{body.Path}.{key}", key);
            if (node is null)
            {
                return null;
            }

            var path = $"{body.Path}.{key}";
            var value = node.Value;
            if (kind == ComponentKinds.Image)
            {
                Add(path, "Templates.Checker.BuildOnly", $"{key} belongs to a component built from a repository, not to one started from an image.");
                return null;
            }

            if (value.Length is 0 or > TemplateLanguage.PathLength
                || value.StartsWith('/')
                || value.Contains('\\', StringComparison.Ordinal)
                || value.Contains(':', StringComparison.Ordinal)
                || value.Split('/').Any(static s => s == ".."))
            {
                Add(path, "Templates.Checker.RepoPath", $"{key} is a path inside the repository: relative, with no '..', no ':' and no backslash.");
                return null;
            }

            return value;
        }

        private List<string> ReadAfter(YamlMap body)
        {
            var result = new List<string>();
            var node = body.Get("after");
            var path = $"{body.Path}.after";
            switch (node)
            {
                case null:
                    break;
                case YamlText t:
                    result.Add(t.Value);
                    break;
                case YamlList list:
                    foreach (var item in list.Items)
                    {
                        if (item is YamlText it)
                        {
                            result.Add(it.Value);
                        }
                        else
                        {
                            Add(item.Path, "Templates.Checker.NotText", "after names components as text.");
                        }
                    }

                    break;
                default:
                    Add(path, "Templates.Checker.NotText", "after is a component name or a list of them.");
                    break;
            }

            return result;
        }

        private List<EnvironmentSetting> ReadEnvironment(YamlMap body)
        {
            var result = new List<EnvironmentSetting>();
            var node = body.Get("env");
            if (node is null)
            {
                return result;
            }

            var path = $"{body.Path}.env";
            if (node is not YamlMap map)
            {
                Add(path, "Templates.Checker.NotAMap", "env must be a map of variable names and text values.");
                return result;
            }

            if (map.Entries.Count > TemplateLanguage.MaxEnvironmentSettings)
            {
                Add(path, "Templates.Checker.TooMany", $"A component has at most {TemplateLanguage.MaxEnvironmentSettings} environment settings.");
            }

            foreach (var entry in map.Entries)
            {
                if (entry.Key.Length > TemplateLanguage.EnvironmentNameLength || !EnvironmentNamePattern().IsMatch(entry.Key))
                {
                    Add(entry.Value.Path, "Templates.Checker.EnvironmentName", $"'{entry.Key}' is not a variable name: letters, digits and '_', not starting with a digit, with single dots inside.");
                }

                if (entry.Value is not YamlText value)
                {
                    Add(entry.Value.Path, "Templates.Checker.NotText", "An environment value must be text.");
                }
                else if (value.Value.Length > TemplateLanguage.EnvironmentValueLength)
                {
                    Add(entry.Value.Path, "Templates.Checker.Length", $"An environment value is at most {TemplateLanguage.EnvironmentValueLength} characters.");
                }
                else
                {
                    result.Add(new EnvironmentSetting(entry.Key, value.Value));
                }
            }

            return result;
        }

        /// <summary>The rules between components: names, <c>after</c>, exposure, placeholders and the order. Returns the components in start order, or null when it cannot.</summary>
        private List<Draft>? CrossChecks(List<Draft> drafts)
        {
            var byName = new Dictionary<string, Draft>(StringComparer.Ordinal);
            foreach (var d in drafts)
            {
                byName[d.Name] = d;
            }

            if (drafts.Any(static d => d.Expose) && hostNameCount == 0)
            {
                Add("hostNames", "Templates.Checker.HostNamesRequired", "A component is exposed, so the template needs a pool of host names.");
            }

            foreach (var d in drafts)
            {
                if (d.Once && d.Expose)
                {
                    Add($"{d.Path}.expose", "Templates.Checker.OnceExposed", "A one-time step runs to completion and is never exposed.");
                }

                for (var i = 0; i < d.After.Count; i++)
                {
                    var target = d.After[i];
                    var at = $"{d.Path}.after";
                    if (target == d.Name)
                    {
                        Add(at, "Templates.Checker.AfterSelf", $"The component '{d.Name}' cannot wait for itself.");
                    }
                    else if (!byName.ContainsKey(target))
                    {
                        Add(at, "Templates.Checker.AfterUnknown", $"after names '{target}', which is not a component of this version.");
                    }
                }

                CheckPlaceholders(d, byName);
            }

            var order = StartOrder(drafts, byName);
            PlaceholderCycles(drafts, byName);
            return errors.Count > 0 ? null : order;
        }

        private List<Draft>? StartOrder(List<Draft> drafts, Dictionary<string, Draft> byName)
        {
            var remaining = new List<Draft>(drafts);
            var started = new HashSet<string>(StringComparer.Ordinal);
            var ordered = new List<Draft>();
            while (remaining.Count > 0)
            {
                var next = remaining.FirstOrDefault(d => d.After.All(a => started.Contains(a) || a == d.Name || !byName.ContainsKey(a)));
                if (next is null)
                {
                    foreach (var d in remaining)
                    {
                        Add($"{d.Path}.after", "Templates.Checker.AfterCycle", $"The component '{d.Name}' is part of a cycle of after: {string.Join(" -> ", Cycle(d, byName))}.");
                    }

                    return null;
                }

                remaining.Remove(next);
                started.Add(next.Name);
                ordered.Add(next);
            }

            return ordered;
        }

        private static List<string> Cycle(Draft start, Dictionary<string, Draft> byName)
        {
            var path = new List<string> { start.Name };
            var current = start;
            var seen = new HashSet<string>(StringComparer.Ordinal) { start.Name };
            while (true)
            {
                var next = current.After.FirstOrDefault(a => byName.ContainsKey(a));
                if (next is null)
                {
                    return path;
                }

                path.Add(next);
                if (!seen.Add(next))
                {
                    return path;
                }

                current = byName[next];
            }
        }

        private static IEnumerable<(string Where, string Value)> PlaceholderSites(Draft d)
        {
            foreach (var e in d.Environment)
            {
                yield return ($"{d.Path}.env.{e.Name}", e.ValueTemplate);
            }

            if (d.Command is not null)
            {
                yield return ($"{d.Path}.command", d.Command);
            }
        }

        private void CheckPlaceholders(Draft d, Dictionary<string, Draft> byName)
        {
            foreach (var (where, value) in PlaceholderSites(d))
            {
                foreach (var token in Tokens(value, where))
                {
                    var problem = Problem(token, byName);
                    if (problem is not null)
                    {
                        Add(where, "Templates.Checker.Placeholder", $"{{{{{token}}}}}: {problem}");
                    }
                }
            }
        }

        private IEnumerable<string> Tokens(string value, string where)
        {
            var matched = PlaceholderPattern().Replace(value, "");
            if (matched.Contains("{{", StringComparison.Ordinal) || matched.Contains("}}", StringComparison.Ordinal))
            {
                Add(where, "Templates.Checker.Placeholder", "A '{{' or '}}' without its pair: a placeholder is {{name}}.");
            }

            foreach (Match m in PlaceholderPattern().Matches(value))
            {
                yield return m.Groups[1].Value.Trim();
            }
        }

        private string? Problem(string token, Dictionary<string, Draft> byName)
        {
            if (token == "env")
            {
                return null;
            }

            if (token == "database.connectionString")
            {
                return _engine == DatabaseEngines.None ? "the template has no database." : null;
            }

            if (token.StartsWith("secret.", StringComparison.Ordinal))
            {
                var secret = token["secret.".Length..];
                return secret.Length <= TemplateLanguage.SecretNameLength && SecretNamePattern().IsMatch(secret)
                    ? null
                    : $"a secret is named with lower-case letters, digits and '_', at most {TemplateLanguage.SecretNameLength}.";
            }

            if (token.EndsWith(".url", StringComparison.Ordinal))
            {
                var component = token[..^".url".Length];
                if (!byName.TryGetValue(component, out var target))
                {
                    return $"'{component}' is not a component of this version.";
                }

                return target.Expose ? null : $"'{component}' is not exposed, so it has no address.";
            }

            return "an unknown placeholder. Known: {{env}}, {{database.connectionString}}, {{<component>.url}}, {{secret.<name>}}.";
        }

        private void PlaceholderCycles(List<Draft> drafts, Dictionary<string, Draft> byName)
        {
            // A component that uses {{other.url}} depends on other; a cycle of such references cannot be filled in.
            var uses = drafts.ToDictionary(
                static d => d.Name,
                d => PlaceholderSites(d)
                    .SelectMany(s => PlaceholderPattern().Matches(s.Value).Select(static m => m.Groups[1].Value.Trim()))
                    .Where(static t => t.EndsWith(".url", StringComparison.Ordinal))
                    .Select(static t => t[..^".url".Length])
                    .Where(byName.ContainsKey)
                    .Distinct(StringComparer.Ordinal)
                    .ToList(),
                StringComparer.Ordinal);
            var state = new Dictionary<string, int>(StringComparer.Ordinal);
            var reported = new HashSet<string>(StringComparer.Ordinal);
            foreach (var d in drafts)
            {
                Visit(d.Name, [], uses, state, byName, reported);
            }
        }

        private void Visit(string name, List<string> stack, Dictionary<string, List<string>> uses, Dictionary<string, int> state, Dictionary<string, Draft> byName, HashSet<string> reported)
        {
            if (state.TryGetValue(name, out var s))
            {
                if (s == 1)
                {
                    var from = stack.IndexOf(name);
                    var members = stack.Skip(from).ToList();
                    if (members.Any(m => reported.Add(m)))
                    {
                        Add(byName[name].Path, "Templates.Checker.PlaceholderCycle",
                            $"Placeholders refer to each other in a cycle: {string.Join(" -> ", members.Append(name))}.");
                    }
                }

                return;
            }

            state[name] = 1;
            stack.Add(name);
            foreach (var next in uses[name])
            {
                Visit(next, stack, uses, state, byName, reported);
            }

            stack.RemoveAt(stack.Count - 1);
            state[name] = 2;
        }
    }
}
