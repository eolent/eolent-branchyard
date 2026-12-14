using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Branchyard.Environments.Application.Rendering;
using Branchyard.Templates.Contracts;

namespace Branchyard.Environments.Tests;

/// <summary>
/// The Compose renderer (PRD D4, D5, E7) on the public example template of the templates PRD (section 3), in the variant this build can run: <c>database: none</c>, so the connection strings become a generated
/// secret. The expected text is a golden file: a change of the rendering changes the file in the same pull request, where a reviewer sees it.
/// </summary>
public sealed class ComposeRendererTests
{
    private static readonly ProxySettings Proxy = new("preview.example.test", "proxy", "websecure", "letsencrypt");

    private static VersionComponent Built(string name, int position, string project, int? port, bool exposed, bool once, IReadOnlyList<VersionSetting> env, IReadOnlyList<string> after, int memory = 512)
        => new(name, position, "build", Guid.Parse($"00000000-0000-4000-8000-00000000000{position + 1}"), project, null, "Dockerfile", ".", null, port, exposed, once, memory, 0.5m, env, after);

    /// <summary>The example of the templates PRD, section 3, with <c>database: none</c>.</summary>
    internal static VersionDefinition WebShop() => new("none", null,
    [
        Built("migrator", 0, "acme/shop-migrator", null, false, true, [new("ConnectionStrings__Main", "Server=db;Password={{secret.dbPassword}}")], []),
        Built("api", 1, "acme/shop-api", 8080, true, false, [new("ConnectionStrings__Main", "Server=db;Password={{secret.dbPassword}}")], ["migrator"], memory: 1024),
        Built("web", 2, "acme/shop-web", 8080, true, false, [new("API_URL", "{{api.url}}"), new("ENVIRONMENT", "{{env}}")], ["api"]),
    ]);

    /// <summary>The example with a database: the migrator and the API get the connection string, the web does not.</summary>
    internal static VersionDefinition WithDatabase() => new("sqlserver", "shop_{{env}}",
    [
        Built("migrator", 0, "acme/shop-migrator", null, false, true, [new("ConnectionStrings__Main", "{{database.connectionString}}")], []),
        Built("api", 1, "acme/shop-api", 8080, true, false, [new("ConnectionStrings__Main", "{{database.connectionString}}")], ["migrator"], memory: 1024),
        Built("web", 2, "acme/shop-web", 8080, true, false, [new("API_URL", "{{api.url}}")], ["api"]),
    ]);

    internal static readonly DatabaseInput Database = new("sqlserver,1433", "branchyard-db", "shop_shopa", "by_shopa");

    internal static RenderInput Input(VersionDefinition definition, IReadOnlyDictionary<string, string>? secrets = null) => new(
        "by-shopa",
        "shopa",
        definition,
        definition.Components.Where(static c => c.Kind == "build").ToDictionary(static c => c.Name, static c => "/etc/komodo/repos/by-shopa-" + c.Name),
        "/etc/komodo/repos",
        secrets ?? new Dictionary<string, string> { ["dbPassword"] = "[secret:dbPassword]" },
        Proxy);

    private static string Golden(string name) => File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "Fixtures", "render", name)).ReplaceLineEndings("\n");

    [Fact]
    public void D4_the_example_template_renders_to_the_golden_file()
    {
        var text = ComposeRenderer.Render(Input(WebShop()));
        if (System.Environment.GetEnvironmentVariable("BRANCHYARD_UPDATE_GOLDEN") == "1")
        {
            // Rewrites the file in the source tree (found above the test output); review the change before you commit it.
            var directory = new DirectoryInfo(AppContext.BaseDirectory);
            while (directory is not null && !File.Exists(Path.Combine(directory.FullName, "Branchyard.Environments.Tests.csproj")))
            {
                directory = directory.Parent;
            }

            File.WriteAllText(Path.Combine(directory!.FullName, "Fixtures", "render", "web-shop.compose.yaml"), text);
            Assert.Fail("The golden file was rewritten. Review it and run the tests again.");
        }

        Assert.Equal(Golden("web-shop.compose.yaml"), text);
    }

    [Fact]
    public void D4_the_same_input_always_gives_the_same_text()
        => Assert.Equal(ComposeRenderer.Render(Input(WebShop())), ComposeRenderer.Render(Input(WebShop())));

    [Fact]
    public void D4_the_rendering_writes_no_privileged_mode_host_path_socket_or_published_port()
    {
        var text = ComposeRenderer.Render(Input(WebShop()));
        foreach (var refused in new[] { "privileged", "docker.sock", "volumes:", "ports:", "network_mode", "cap_add", "pid:", "devices" })
        {
            Assert.DoesNotContain(refused, text, StringComparison.Ordinal);
        }
    }

    [Fact]
    public void D4_an_environment_variable_name_with_a_dot_is_written_as_it_is()
    {
        var definition = new VersionDefinition("none", null, [Built("api", 0, "acme/shop-api", null, false, false, [new("ConnectionStrings__Main.Db", "x")], [])]);
        Assert.Contains("      ConnectionStrings__Main.Db: \"x\"\n", ComposeRenderer.Render(Input(definition)), StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("A.")]
    [InlineData("A..B")]
    [InlineData(".A")]
    public void D4_an_environment_variable_name_with_a_stray_dot_is_refused(string name)
    {
        var definition = new VersionDefinition("none", null, [Built("api", 0, "acme/shop-api", null, false, false, [new(name, "x")], [])]);
        Assert.Equal("Environments.Render.BadSetting", Assert.Throws<RenderException>(() => ComposeRenderer.Render(Input(definition))).Code);
    }

    [Fact]
    public void D5_a_secret_value_is_written_with_its_dollar_signs_doubled()
    {
        var text = ComposeRenderer.Render(Input(WebShop(), new Dictionary<string, string> { ["dbPassword"] = "a$b\"c" }));
        Assert.Contains("Server=db;Password=a$$b\\\"c", text, StringComparison.Ordinal);
    }

    [Fact]
    public void D4_an_engine_this_build_does_not_know_is_refused()
    {
        var failure = Assert.Throws<RenderException>(() => ComposeRenderer.Render(Input(WebShop() with { DatabaseEngine = "oracle", DatabaseNamePattern = "shop_{{env}}" })));
        Assert.Equal("Environments.Render.DatabaseNotSupported", failure.Code);
    }

    [Theory]
    [InlineData("/var/run")]
    [InlineData("/etc/komodo/repos/../../../var/run")]
    [InlineData("/var/run/docker.sock")]
    [InlineData("relative/path")]
    public void D4_a_clone_outside_the_clone_root_is_refused(string directory)
    {
        var input = Input(WebShop());
        var clones = input.CloneDirectories.ToDictionary(static p => p.Key, static p => p.Value);
        clones["api"] = directory;
        Assert.Equal("Environments.Render.HostPath", Assert.Throws<RenderException>(() => ComposeRenderer.Render(input with { CloneDirectories = clones })).Code);
    }

    [Fact]
    public void D4_a_dockerfile_that_leaves_its_repository_is_refused()
    {
        var definition = WebShop();
        var api = definition.Components[1] with { Dockerfile = "../../../../etc/passwd" };
        var changed = definition with { Components = [definition.Components[0], api, definition.Components[2]] };
        Assert.Equal("Environments.Render.HostPath", Assert.Throws<RenderException>(() => ComposeRenderer.Render(Input(changed))).Code);
    }

    [Theory]
    [InlineData("{{database.connectionString}}", "Environments.Render.DatabaseNotSupported")]
    [InlineData("{{secret.other}}", "Environments.Render.UnknownSecret")]
    [InlineData("{{migrator.url}}", "Environments.Render.UnknownPlaceholder")]
    [InlineData("{{host.path}}", "Environments.Render.UnknownPlaceholder")]
    public void D4_an_unknown_placeholder_is_refused(string value, string code)
    {
        var definition = WebShop();
        var web = definition.Components[2] with { Environment = [new("X", value)] };
        var changed = definition with { Components = [definition.Components[0], definition.Components[1], web] };
        Assert.Equal(code, Assert.Throws<RenderException>(() => ComposeRenderer.Render(Input(changed))).Code);
    }

    [Fact]
    public void D4_a_component_without_limits_is_refused()
    {
        var definition = WebShop();
        var web = definition.Components[2] with { MemoryLimitMb = 0 };
        var changed = definition with { Components = [definition.Components[0], definition.Components[1], web] };
        Assert.Equal("Environments.Render.NoLimits", Assert.Throws<RenderException>(() => ComposeRenderer.Render(Input(changed))).Code);
    }

    [Fact]
    public void D5_the_secret_names_are_read_from_the_placeholders()
        => Assert.Equal(["dbPassword"], ComposeRenderer.SecretNames(WebShop()));

    [Fact]
    [Trait("requirement", "D6")]
    public void D6_the_connection_string_names_the_environments_own_database_login_and_password()
    {
        var text = ComposeRenderer.Render(Input(WithDatabase(), new Dictionary<string, string> { ["database.password"] = "Aa1pw" }) with { Database = Database });

        Assert.Contains("ConnectionStrings__Main: \"Server=sqlserver,1433;Database=shop_shopa;User ID=by_shopa;Password=Aa1pw;TrustServerCertificate=True;Connect Timeout=60\"", text, StringComparison.Ordinal);
    }

    [Fact]
    [Trait("requirement", "D6")]
    public void D6_only_a_component_that_uses_the_connection_string_joins_the_database_network()
    {
        var text = ComposeRenderer.Render(Input(WithDatabase(), new Dictionary<string, string> { ["database.password"] = "Aa1pw" }) with { Database = Database });

        Assert.Contains("  database:\n    name: \"branchyard-db\"\n    external: true\n", text, StringComparison.Ordinal);
        var web = text[text.IndexOf("  web:", StringComparison.Ordinal)..];
        Assert.DoesNotContain("database", web[..web.IndexOf("\nnetworks:", StringComparison.Ordinal)], StringComparison.Ordinal);
        var migrator = text[text.IndexOf("  migrator:", StringComparison.Ordinal)..text.IndexOf("  api:", StringComparison.Ordinal)];
        Assert.Contains("networks:\n      - default\n      - database\n", migrator, StringComparison.Ordinal);
        var api = text[text.IndexOf("  api:", StringComparison.Ordinal)..text.IndexOf("  web:", StringComparison.Ordinal)];
        Assert.Contains("      - default\n      - proxy\n      - database\n", api, StringComparison.Ordinal);
    }

    [Fact]
    [Trait("requirement", "D6")]
    public void D6_the_rendering_still_passes_the_allowlist_with_a_database()
    {
        var text = ComposeRenderer.Render(Input(WithDatabase(), new Dictionary<string, string> { ["database.password"] = "Aa1pw" }) with { Database = Database });
        foreach (var refused in new[] { "privileged", "docker.sock", "volumes:", "ports:", "network_mode", "cap_add" })
        {
            Assert.DoesNotContain(refused, text, StringComparison.Ordinal);
        }
    }

    [Fact]
    [Trait("requirement", "D6")]
    public void D6_a_template_with_a_database_and_no_server_settings_is_refused()
        => Assert.Equal("Environments.Render.DatabaseNotConfigured", Assert.Throws<RenderException>(() => ComposeRenderer.Render(Input(WithDatabase(), new Dictionary<string, string> { ["database.password"] = "x" }))).Code);

    [Fact]
    [Trait("requirement", "D6")]
    public void D6_a_missing_password_a_none_engine_and_an_unknown_engine_are_refused()
    {
        Assert.Equal("Environments.Render.UnknownSecret", Assert.Throws<RenderException>(() => ComposeRenderer.Render(Input(WithDatabase()) with { Database = Database })).Code);

        var none = new VersionDefinition("none", null, [Built("api", 0, "acme/shop-api", null, false, false, [new("C", "{{database.connectionString}}")], [])]);
        Assert.Equal("Environments.Render.DatabaseNotSupported", Assert.Throws<RenderException>(() => ComposeRenderer.Render(Input(none))).Code);

        var unknown = WithDatabase() with { DatabaseEngine = "oracle" };
        Assert.Equal("Environments.Render.DatabaseNotSupported", Assert.Throws<RenderException>(() => ComposeRenderer.Render(Input(unknown))).Code);
    }

    [Theory]
    [InlineData("sql server")]
    [InlineData("a;Password=x")]
    [InlineData("")]
    public void D6_a_server_name_that_is_not_plain_is_refused(string server)
        => Assert.Equal("Environments.Render.BadDatabase", Assert.Throws<RenderException>(() => ComposeRenderer.Render(Input(WithDatabase(), new Dictionary<string, string> { ["database.password"] = "Aa1pw" }) with { Database = Database with { Server = server } })).Code);

    [Theory]
    [InlineData("shop-x")]
    [InlineData("x;DROP")]
    public void D6_a_database_name_or_login_that_is_not_plain_is_refused(string name)
    {
        var secrets = new Dictionary<string, string> { ["database.password"] = "Aa1pw" };
        Assert.Equal("Environments.Render.BadDatabase", Assert.Throws<RenderException>(() => ComposeRenderer.Render(Input(WithDatabase(), secrets) with { Database = Database with { Name = name } })).Code);
        Assert.Equal("Environments.Render.BadDatabase", Assert.Throws<RenderException>(() => ComposeRenderer.Render(Input(WithDatabase(), secrets) with { Database = Database with { Login = name } })).Code);
    }
}
