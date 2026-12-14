using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;
using Branchyard.Templates.Contracts;

namespace Branchyard.Environments.Application.Rendering;

/// <summary>Where the environment's exposed components are reached (the proxy's settings of the installation).</summary>
/// <param name="RootDomain">The domain under which every address is made: <c>&lt;component&gt;-&lt;host name&gt;.&lt;root domain&gt;</c> (PRD E7).</param>
/// <param name="Network">The proxy's Docker network, which must exist (it is <c>external</c> in the rendering).</param>
/// <param name="EntryPoint">The proxy's entry point for the routers.</param>
/// <param name="CertResolver">The proxy's certificate resolver, or empty when the proxy has a default certificate.</param>
public sealed record ProxySettings(string RootDomain, string Network, string EntryPoint, string CertResolver);

/// <summary>Where an environment's own database is (PRD D6), as its containers reach it. The password is the generated secret <see cref="ComposeRenderer.DatabasePasswordSecret"/>.</summary>
/// <param name="Server">The server address of a connection string, for example <c>sqlserver,1433</c>.</param>
/// <param name="Network">The Docker network that reaches the server; it must exist (it is <c>external</c> in the rendering).</param>
/// <param name="Name">The database name.</param>
/// <param name="Login">The environment's own login.</param>
public sealed record DatabaseInput(string Server, string Network, string Name, string Login);

/// <summary>Everything the renderer reads (PRD D4). It has no I/O: the same input always gives the same text.</summary>
/// <param name="ProjectName">The Compose project of the environment (the engine's stack name); lower-case letters, digits and hyphens.</param>
/// <param name="HostName">The environment's host name from the template's pool.</param>
/// <param name="Definition">The normalised definition of the template version.</param>
/// <param name="CloneDirectories">For every built component, the absolute directory on the server where the engine cloned its commit.</param>
/// <param name="CloneRoot">The directory under which every clone lives; a build context outside it is refused.</param>
/// <param name="Secrets">The values of the environment's generated secrets by name: real values for the engine, placeholders for the stored copy (PRD D5).</param>
/// <param name="Proxy">The proxy's settings.</param>
/// <param name="Database">The environment's database, or null when the template has none.</param>
public sealed record RenderInput(
    string ProjectName,
    string HostName,
    VersionDefinition Definition,
    IReadOnlyDictionary<string, string> CloneDirectories,
    string CloneRoot,
    IReadOnlyDictionary<string, string> Secrets,
    ProxySettings Proxy,
    DatabaseInput? Database = null);

/// <summary>A rendering that cannot be made (PRD D4): the deployment fails before anything reaches the engine.</summary>
public sealed class RenderException : Exception
{
    /// <summary>Creates the refusal.</summary>
    public RenderException(string code, string message)
        : base(message) => Code = code;

    /// <summary>Creates the refusal with the default code.</summary>
    public RenderException()
        : this("Environments.Render.Refused", "The rendering was refused.")
    {
    }

    /// <summary>Creates the refusal with the default code.</summary>
    public RenderException(string message)
        : this("Environments.Render.Refused", message)
    {
    }

    /// <summary>Creates the refusal with the default code.</summary>
    public RenderException(string message, Exception innerException)
        : base(message, innerException) => Code = "Environments.Render.Refused";

    /// <summary>A stable code.</summary>
    public string Code { get; } = "Environments.Render.Refused";
}

/// <summary>
/// The Compose renderer (PRD D4, D5, E7; module map section 5): a template version's definition plus the environment's facts in, one Compose file out. It writes <b>only</b> the settings of
/// <see cref="AllowedServiceKeys"/> and refuses privileged containers, host paths and the container engine's socket, so a template can never take over the server: the template language cannot
/// say any of them (templates PRD C5), and the renderer checks its own input and output again, so a bug elsewhere cannot either.
/// </summary>
public static partial class ComposeRenderer
{
    /// <summary>The only keys a service of the rendering may have. Nothing else is ever written (no <c>privileged</c>, <c>volumes</c>, <c>ports</c>, <c>network_mode</c>, <c>cap_add</c>, <c>devices</c>, <c>pid</c>, ...).</summary>
    public static readonly IReadOnlyList<string> AllowedServiceKeys =
        ["image", "build", "command", "environment", "depends_on", "restart", "mem_limit", "cpus", "labels", "networks"];

    /// <summary>The keys of <c>build</c>.</summary>
    public static readonly IReadOnlyList<string> AllowedBuildKeys = ["context", "dockerfile"];

    /// <summary>The placeholder of the environment's connection string (templates PRD C6): <c>Server=...;Database=...;User ID=...;Password=...</c>, the ADO.NET form.</summary>
    public const string DatabaseConnectionPlaceholder = "database.connectionString";

    /// <summary>The name under which the database login's generated password is kept among the environment's secrets (PRD D5). Template secrets cannot have it: their names have no dot.</summary>
    public const string DatabasePasswordSecret = "database.password";

    /// <summary>Renders the Compose text.</summary>
    /// <exception cref="RenderException">The input asks for something the renderer does not write.</exception>
    public static string Render(RenderInput input)
    {
        ArgumentNullException.ThrowIfNull(input);
        CheckName(input.ProjectName, "project name");
        CheckHostName(input.HostName);
        CheckProxy(input.Proxy);
        var definition = input.Definition;
        if (definition.DatabaseEngine is not ("none" or "sqlserver"))
        {
            throw new RenderException("Environments.Render.DatabaseNotSupported", $"The database engine '{definition.DatabaseEngine}' is not supported by this build of Branchyard.");
        }

        if (definition.DatabaseEngine == "sqlserver")
        {
            CheckDatabase(input);
        }

        if (definition.Components.Count == 0)
        {
            throw new RenderException("Environments.Render.NoComponents", "The template version has no components.");
        }

        var cloneRoot = NormaliseAbsolute(input.CloneRoot, "the clone root");
        var byName = definition.Components.ToDictionary(static c => c.Name, StringComparer.Ordinal);
        var services = new List<(string Name, List<(string Key, Node Value)> Keys)>();
        foreach (var component in definition.Components.OrderBy(static c => c.Position))
        {
            services.Add((component.Name, Service(component, input, byName, cloneRoot)));
        }

        var anyExposed = definition.Components.Any(static c => c.IsExposed);
        var anyDatabase = definition.Components.Any(UsesDatabase);
        var text = new StringBuilder();
        text.Append("# Rendered by Branchyard: do not edit. Project ").Append(input.ProjectName).Append(", host name ").Append(input.HostName).Append('\n');
        text.Append("services:\n");
        foreach (var (name, keys) in services)
        {
            foreach (var (key, _) in keys)
            {
                // The output check: a key outside the list is a bug of this class and never reaches the engine.
                if (!AllowedServiceKeys.Contains(key, StringComparer.Ordinal))
                {
                    throw new RenderException("Environments.Render.KeyNotAllowed", $"The rendering would write '{key}', which is not an allowed Compose setting.");
                }
            }

            text.Append("  ").Append(name).Append(":\n");
            foreach (var (key, value) in keys)
            {
                Write(text, 4, key, value);
            }
        }

        if (anyExposed)
        {
            text.Append("networks:\n");
            text.Append("  proxy:\n");
            text.Append("    name: ").Append(Quote(input.Proxy.Network)).Append('\n');
            text.Append("    external: true\n");
        }

        if (anyDatabase)
        {
            if (!anyExposed)
            {
                text.Append("networks:\n");
            }

            text.Append("  database:\n");
            text.Append("    name: ").Append(Quote(input.Database!.Network)).Append('\n');
            text.Append("    external: true\n");
        }

        return text.ToString();
    }

    /// <summary>The address of an exposed component (PRD E7): <c>https://&lt;component&gt;-&lt;host name&gt;.&lt;root domain&gt;</c>.</summary>
    public static string Url(string component, string hostName, string rootDomain) => "https://" + Host(component, hostName, rootDomain);

    /// <summary>The host of an exposed component.</summary>
    public static string Host(string component, string hostName, string rootDomain) => $"{component}-{hostName}.{rootDomain}";

    /// <summary>The names of the generated secrets a definition uses (<c>{{secret.&lt;name&gt;}}</c>), in order of first use.</summary>
    public static IReadOnlyList<string> SecretNames(VersionDefinition definition)
    {
        ArgumentNullException.ThrowIfNull(definition);
        var names = new List<string>();
        foreach (var setting in definition.Components.SelectMany(static c => c.Environment))
        {
            foreach (Match match in Placeholder().Matches(setting.ValueTemplate))
            {
                var inner = match.Groups[1].Value.Trim();
                if (inner.StartsWith("secret.", StringComparison.Ordinal) && !names.Contains(inner["secret.".Length..], StringComparer.Ordinal))
                {
                    names.Add(inner["secret.".Length..]);
                }
            }
        }

        return names;
    }

    private static List<(string Key, Node Value)> Service(VersionComponent component, RenderInput input, Dictionary<string, VersionComponent> byName, string cloneRoot)
    {
        CheckName(component.Name, "component name");
        var keys = new List<(string Key, Node Value)>();
        switch (component.Kind)
        {
            case "image":
                if (string.IsNullOrWhiteSpace(component.Image))
                {
                    throw new RenderException("Environments.Render.NoImage", $"The component '{component.Name}' names no image.");
                }

                keys.Add(("image", new Scalar(component.Image)));
                break;
            case "build":
                if (!input.CloneDirectories.TryGetValue(component.Name, out var clone))
                {
                    throw new RenderException("Environments.Render.NoClone", $"The component '{component.Name}' has no clone.");
                }

                var directory = NormaliseAbsolute(clone, "the clone of " + component.Name);
                if (!directory.StartsWith(cloneRoot + "/", StringComparison.Ordinal))
                {
                    throw new RenderException("Environments.Render.HostPath", $"The clone of '{component.Name}' is outside the clone root.");
                }

                var context = Relative(component.BuildContext, component.Name, "context");
                var dockerfile = Relative(component.Dockerfile, component.Name, "dockerfile") ?? "Dockerfile";
                keys.Add(("build", new Map([
                    ("context", new Scalar(context is null ? directory : directory + "/" + context)),
                    ("dockerfile", new Scalar(dockerfile)),
                ])));
                break;
            default:
                throw new RenderException("Environments.Render.UnknownKind", $"The component '{component.Name}' has the kind '{component.Kind}', which the renderer does not know.");
        }

        if (component.Command is { Length: > 0 } command)
        {
            keys.Add(("command", new Scalar(Fill(command, component.Name, input, byName))));
        }

        if (component.Environment.Count > 0)
        {
            var entries = new List<(string, Node)>();
            foreach (var setting in component.Environment)
            {
                if (!EnvironmentName().IsMatch(setting.Name))
                {
                    throw new RenderException("Environments.Render.BadSetting", $"'{setting.Name}' of '{component.Name}' is not a name of an environment variable.");
                }

                entries.Add((setting.Name, new Scalar(Fill(setting.ValueTemplate, component.Name, input, byName))));
            }

            keys.Add(("environment", new Map(entries)));
        }

        if (component.After.Count > 0)
        {
            var waits = new List<(string, Node)>();
            foreach (var after in component.After)
            {
                if (!byName.TryGetValue(after, out var other))
                {
                    throw new RenderException("Environments.Render.UnknownComponent", $"'{component.Name}' waits for '{after}', which is not a component of the version.");
                }

                // After a one-time step: it finished successfully. After a running component: it started (the language has no health check yet, templates PRD C2).
                waits.Add((after, new Map([("condition", new Scalar(other.IsOneTime ? "service_completed_successfully" : "service_started", Quoted: false))])));
            }

            keys.Add(("depends_on", new Map(waits)));
        }

        keys.Add(("restart", new Scalar(component.IsOneTime ? "no" : "unless-stopped")));
        if (component.MemoryLimitMb <= 0 || component.CpuLimit <= 0)
        {
            throw new RenderException("Environments.Render.NoLimits", $"The component '{component.Name}' has no memory or CPU limit (templates PRD C7).");
        }

        keys.Add(("mem_limit", new Scalar(component.MemoryLimitMb.ToString(CultureInfo.InvariantCulture) + "m")));
        keys.Add(("cpus", new Scalar(component.CpuLimit.ToString("0.##", CultureInfo.InvariantCulture))));
        if (component.IsExposed)
        {
            if (component.Port is not { } port || port is < 1 or > 65535)
            {
                throw new RenderException("Environments.Render.NoPort", $"The exposed component '{component.Name}' has no port.");
            }

            var router = input.ProjectName + "-" + component.Name;
            var labels = new List<(string, Node)>
            {
                ("traefik.enable", new Scalar("true")),
                ("traefik.docker.network", new Scalar(input.Proxy.Network)),
                ($"traefik.http.routers.{router}.rule", new Scalar($"Host(`{Host(component.Name, input.HostName, input.Proxy.RootDomain)}`)")),
                ($"traefik.http.routers.{router}.entrypoints", new Scalar(input.Proxy.EntryPoint)),
                ($"traefik.http.routers.{router}.tls", new Scalar("true")),
            };
            if (input.Proxy.CertResolver.Length > 0)
            {
                labels.Add(($"traefik.http.routers.{router}.tls.certresolver", new Scalar(input.Proxy.CertResolver)));
            }

            labels.Add(($"traefik.http.services.{router}.loadbalancer.server.port", new Scalar(port.ToString(CultureInfo.InvariantCulture))));
            keys.Add(("labels", new Map(labels)));
        }

        var joined = new List<Node> { new Scalar("default", Quoted: false) };
        if (component.IsExposed)
        {
            joined.Add(new Scalar("proxy", Quoted: false));
        }

        if (UsesDatabase(component))
        {
            joined.Add(new Scalar("database", Quoted: false));
        }

        if (joined.Count > 1)
        {
            keys.Add(("networks", new Seq(joined)));
        }

        return keys;
    }

    // Whether the component's command or one of its settings asks for the connection string: only such a component joins the database network.
    private static bool UsesDatabase(VersionComponent component)
        => (component.Command is { } command && command.Contains("{{database.connectionString}}", StringComparison.Ordinal))
            || component.Environment.Any(static e => e.ValueTemplate.Contains("{{database.connectionString}}", StringComparison.Ordinal));

    private static string ConnectionString(string component, RenderInput input)
    {
        if (input.Database is not { } database)
        {
            throw new RenderException("Environments.Render.DatabaseNotSupported", $"'{component}' uses {{{{{DatabaseConnectionPlaceholder}}}}}, but the template has no database.");
        }

        return input.Secrets.TryGetValue(DatabasePasswordSecret, out var password)
            ? $"Server={database.Server};Database={database.Name};User ID={database.Login};Password={password};TrustServerCertificate=True;Connect Timeout=60"
            : throw new RenderException("Environments.Render.UnknownSecret", "The environment has no password for its database login.");
    }

    private static void CheckDatabase(RenderInput input)
    {
        if (input.Database is not { } database)
        {
            throw new RenderException("Environments.Render.DatabaseNotConfigured", "The template needs a database, and the settings Environments.Database.Address and Environments.Database.Network are not both set.");
        }

        if (!DatabaseServerPattern().IsMatch(database.Server) || !TokenPattern().IsMatch(database.Network) || !DatabaseIdentifierPattern().IsMatch(database.Name) || !DatabaseIdentifierPattern().IsMatch(database.Login))
        {
            throw new RenderException("Environments.Render.BadDatabase", "The database server, network, name or login is not a plain name.");
        }

        if (!input.Secrets.ContainsKey(DatabasePasswordSecret))
        {
            throw new RenderException("Environments.Render.UnknownSecret", "The environment has no password for its database login.");
        }
    }

    // Fills the placeholders of one value (templates PRD C6). Anything that is not a known placeholder is refused, never passed on.
    private static string Fill(string template, string component, RenderInput input, Dictionary<string, VersionComponent> byName)
        => Placeholder().Replace(template, match =>
        {
            var inner = match.Groups[1].Value.Trim();
            if (inner == "env")
            {
                return input.HostName;
            }

            if (inner == DatabaseConnectionPlaceholder)
            {
                return ConnectionString(component, input);
            }

            if (inner.StartsWith("secret.", StringComparison.Ordinal))
            {
                var name = inner["secret.".Length..];
                return input.Secrets.TryGetValue(name, out var value)
                    ? value
                    : throw new RenderException("Environments.Render.UnknownSecret", $"'{component}' uses the secret '{name}', which the environment does not have.");
            }

            if (inner.EndsWith(".url", StringComparison.Ordinal))
            {
                var target = inner[..^".url".Length];
                return byName.TryGetValue(target, out var other) && other.IsExposed
                    ? Url(target, input.HostName, input.Proxy.RootDomain)
                    : throw new RenderException("Environments.Render.UnknownPlaceholder", $"'{component}' uses {{{{{inner}}}}}, but '{target}' is not an exposed component.");
            }

            throw new RenderException("Environments.Render.UnknownPlaceholder", $"'{component}' uses the unknown placeholder {{{{{inner}}}}}.");
        });

    private static string? Relative(string? path, string component, string what)
    {
        if (string.IsNullOrWhiteSpace(path) || path == ".")
        {
            return null;
        }

        var parts = path.Replace('\\', '/').Split('/', StringSplitOptions.RemoveEmptyEntries);
        if (path.StartsWith('/') || path.Contains('\\', StringComparison.Ordinal) || parts.Any(static p => p is ".." || p.Contains(':', StringComparison.Ordinal)) || path.Contains("docker.sock", StringComparison.OrdinalIgnoreCase))
        {
            throw new RenderException("Environments.Render.HostPath", $"The {what} of '{component}' leaves its repository.");
        }

        return string.Join('/', parts.Where(static p => p != "."));
    }

    private static string NormaliseAbsolute(string path, string what)
    {
        if (string.IsNullOrWhiteSpace(path) || !path.StartsWith('/') || path.Contains('\\', StringComparison.Ordinal)
            || path.Split('/').Any(static p => p is ".." or ".") || path.Contains("docker.sock", StringComparison.OrdinalIgnoreCase) || path.Any(char.IsControl))
        {
            throw new RenderException("Environments.Render.HostPath", $"{what} is not an absolute path inside the server's clone directory.");
        }

        var trimmed = path.TrimEnd('/');
        return trimmed.Length == 0 || trimmed is "/proc" or "/sys" or "/dev" or "/etc" or "/var" or "/root"
            ? throw new RenderException("Environments.Render.HostPath", $"{what} may not be '{path}'.")
            : trimmed;
    }

    private static void CheckName(string name, string what)
    {
        if (!ProjectNamePattern().IsMatch(name))
        {
            throw new RenderException("Environments.Render.BadName", $"The {what} '{name}' is not lower-case letters, digits and hyphens.");
        }
    }

    private static void CheckHostName(string name)
    {
        if (!HostNamePattern().IsMatch(name))
        {
            throw new RenderException("Environments.Render.BadName", $"The host name '{name}' is not lower-case letters and digits.");
        }
    }

    private static void CheckProxy(ProxySettings proxy)
    {
        if (!DomainPattern().IsMatch(proxy.RootDomain))
        {
            throw new RenderException("Environments.Render.NoRootDomain", "The setting Environments.Proxy.RootDomain is not a domain name.");
        }

        if (!TokenPattern().IsMatch(proxy.Network) || !TokenPattern().IsMatch(proxy.EntryPoint) || (proxy.CertResolver.Length > 0 && !TokenPattern().IsMatch(proxy.CertResolver)))
        {
            throw new RenderException("Environments.Render.BadProxy", "The proxy's network, entry point or certificate resolver is not a plain name.");
        }
    }

    private static void Write(StringBuilder text, int indent, string key, Node value)
    {
        text.Append(' ', indent).Append(Key(key)).Append(':');
        switch (value)
        {
            case Scalar scalar:
                text.Append(' ').Append(scalar.Quoted ? Quote(scalar.Value) : scalar.Value).Append('\n');
                break;
            case Map map:
                text.Append('\n');
                foreach (var (k, v) in map.Entries)
                {
                    Write(text, indent + 2, k, v);
                }

                break;
            case Seq seq:
                text.Append('\n');
                foreach (var item in seq.Items.Cast<Scalar>())
                {
                    text.Append(' ', indent + 2).Append("- ").Append(item.Quoted ? Quote(item.Value) : item.Value).Append('\n');
                }

                break;
        }
    }

    // Keys are names the renderer chose or checked (letters, digits, '_', '-', '.'); a label key with a dot is written plain, which YAML reads as the same text.
    private static string Key(string key) => KeyPattern().IsMatch(key) ? key : throw new RenderException("Environments.Render.BadKey", $"'{key}' cannot be a key of the rendering.");

    /// <summary>A YAML double-quoted scalar, with <c>$</c> doubled so Compose never interpolates a value (a value is written as it is meant, PRD D4).</summary>
    internal static string Quote(string value)
    {
        var text = new StringBuilder(value.Length + 2).Append('"');
        foreach (var c in value)
        {
            switch (c)
            {
                case '"':
                    text.Append("\\\"");
                    break;
                case '\\':
                    text.Append("\\\\");
                    break;
                case '\n':
                    text.Append("\\n");
                    break;
                case '\r':
                    text.Append("\\r");
                    break;
                case '\t':
                    text.Append("\\t");
                    break;
                case '$':
                    text.Append("$$");
                    break;
                default:
                    if (char.IsControl(c))
                    {
                        text.Append("\\u").Append(((int)c).ToString("x4", CultureInfo.InvariantCulture));
                    }
                    else
                    {
                        text.Append(c);
                    }

                    break;
            }
        }

        return text.Append('"').ToString();
    }

    [GeneratedRegex(@"\{\{(.*?)\}\}", RegexOptions.CultureInvariant | RegexOptions.Singleline)]
    private static partial Regex Placeholder();

    [GeneratedRegex(@"^[a-z0-9]+(-[a-z0-9]+)*\z", RegexOptions.CultureInvariant)]
    private static partial Regex ProjectNamePattern();

    [GeneratedRegex(@"^[a-z0-9]{1,20}\z", RegexOptions.CultureInvariant)]
    private static partial Regex HostNamePattern();

    [GeneratedRegex(@"^[a-z0-9]([a-z0-9-]*[a-z0-9])?(\.[a-z0-9]([a-z0-9-]*[a-z0-9])?)+\z", RegexOptions.CultureInvariant)]
    private static partial Regex DomainPattern();

    [GeneratedRegex(@"^[A-Za-z0-9][A-Za-z0-9_.-]{0,99}\z", RegexOptions.CultureInvariant)]
    private static partial Regex TokenPattern();

    [GeneratedRegex(@"^[A-Za-z0-9][A-Za-z0-9.-]{0,99}(,[0-9]{1,5})?\z", RegexOptions.CultureInvariant)]
    private static partial Regex DatabaseServerPattern();

    [GeneratedRegex(@"^[A-Za-z0-9_]{1,100}\z", RegexOptions.CultureInvariant)]
    private static partial Regex DatabaseIdentifierPattern();

    // The same rule as the templates checker: single dots inside are allowed (a .NET configuration key such as ConnectionStrings__Main.Db).
    [GeneratedRegex(@"^[A-Za-z_][A-Za-z0-9_]*(\.[A-Za-z0-9_]+)*\z", RegexOptions.CultureInvariant)]
    private static partial Regex EnvironmentName();

    [GeneratedRegex(@"^[A-Za-z0-9_][A-Za-z0-9_.-]*\z", RegexOptions.CultureInvariant)]
    private static partial Regex KeyPattern();

    private abstract record Node;

    private sealed record Scalar(string Value, bool Quoted = true) : Node;

    private sealed record Map(IReadOnlyList<(string Key, Node Value)> Entries) : Node;

    private sealed record Seq(IReadOnlyList<Node> Items) : Node;
}
