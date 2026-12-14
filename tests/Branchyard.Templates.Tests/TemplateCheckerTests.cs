using System.Collections.Generic;
using System.Linq;
using Branchyard.Templates.Application.Checking;

namespace Branchyard.Templates.Tests;

/// <summary>The checker of the template text (PRD C1 to C8, C10 and V1): one case per rule, every error with its path.</summary>
public sealed class TemplateCheckerTests
{
    // The example of the PRD, section 3.
    private const string WebShop = """
        name: web-shop
        database: { engine: sqlserver, name: "shop_{{env}}" }
        hostNames: [shopa, shopb, shopc]
        components:
          migrator: { once: true, project: acme/shop-migrator,
                      env: { ConnectionStrings__Main: "{{database.connectionString}}" } }
          api:      { after: migrator, project: acme/shop-api, port: 8080, expose: true,
                      memory: 1g,
                      env: { ConnectionStrings__Main: "{{database.connectionString}}" } }
          web:      { after: api, project: acme/shop-web, port: 8080, expose: true,
                      env: { API_URL: "{{api.url}}" } }
        """;

    private static CheckResult Check(string text, int hostNames = 3) => TemplateChecker.Check(text, hostNames);

    private static string Wrap(string components, string database = "database: none") => $"{database}\ncomponents:\n{components}";

    [Fact]
    [Trait("requirement", "V1")]
    public void The_example_of_the_PRD_is_valid_and_normalised_in_start_order()
    {
        var result = Check(WebShop);

        Assert.True(result.IsValid, string.Join("; ", result.Errors.Select(static e => $"{e.Path}: {e.Message}")));
        var definition = result.Definition!;
        Assert.Equal("sqlserver", definition.DatabaseEngine);
        Assert.Equal("shop_{{env}}", definition.DatabaseNamePattern);
        Assert.Equal(["migrator", "api", "web"], definition.Components.Select(static c => c.Name));
        Assert.Equal([0, 1, 2], definition.Components.Select(static c => c.Position));
        var migrator = definition.Components[0];
        Assert.True(migrator.IsOneTime);
        Assert.False(migrator.IsExposed);
        Assert.Equal("build", migrator.Kind);
        Assert.Equal("acme/shop-migrator", migrator.ProjectKey);
        Assert.Equal(512, migrator.MemoryLimitMb);
        Assert.Equal(0.5m, migrator.CpuLimit);
        var api = definition.Components[1];
        Assert.Equal(1024, api.MemoryLimitMb);
        Assert.Equal(8080, api.Port);
        Assert.Equal(["migrator"], api.After);
        Assert.Equal(("ConnectionStrings__Main", "{{database.connectionString}}"), (api.Environment[0].Name, api.Environment[0].ValueTemplate));
    }

    [Fact]
    [Trait("requirement", "C2")]
    public void Start_order_follows_after_whatever_the_order_written()
    {
        var text = Wrap("""
              web: { after: api, project: acme/web }
              api: { after: db, image: "nginx:1.27" }
              db:  { image: "postgres:17" }
            """);

        var result = Check(text);

        Assert.True(result.IsValid);
        Assert.Equal(["db", "api", "web"], result.Definition!.Components.Select(static c => c.Name));
    }

    public static TheoryData<string, string, string, string> Refused() => new()
    {
        // The case name, the text, the path of the error and its code.
        { "C1 component name with an upper-case letter", Wrap("  Api: { image: \"nginx:1.27\" }"), "components.Api", "Templates.Checker.ComponentName" },
        { "C1 component name with a double hyphen", Wrap("  a--b: { image: \"nginx:1.27\" }"), "components.a--b", "Templates.Checker.ComponentName" },
        { "C1 component name longer than 30", Wrap($"  {new string('a', 31)}: {{ image: \"nginx:1.27\" }}"), $"components.{new string('a', 31)}", "Templates.Checker.ComponentName" },
        { "C1 host name with a hyphen", "hostNames: [a-b]\n" + Wrap("  a: { image: \"nginx:1.27\" }"), "hostNames[0]", "Templates.Checker.HostName" },
        { "C1 host name longer than 20", "hostNames: [" + new string('a', 21) + "]\n" + Wrap("  a: { image: \"nginx:1.27\" }"), "hostNames[0]", "Templates.Checker.HostName" },
        { "C1 host name twice", "hostNames: [aa, aa]\n" + Wrap("  a: { image: \"nginx:1.27\" }"), "hostNames[1]", "Templates.Checker.HostNameRepeated" },
        { "C2 after an unknown component", Wrap("  a: { image: \"nginx:1.27\", after: nope }"), "components.a.after", "Templates.Checker.AfterUnknown" },
        { "C2 after itself", Wrap("  a: { image: \"nginx:1.27\", after: a }"), "components.a.after", "Templates.Checker.AfterSelf" },
        { "C2 a cycle", Wrap("  a: { image: \"nginx:1.27\", after: b }\n  b: { image: \"nginx:1.27\", after: a }"), "components.a.after", "Templates.Checker.AfterCycle" },
        { "C2 a one-time step that is exposed", "hostNames: [aa]\n" + Wrap("  a: { image: \"nginx:1.27\", once: true, expose: true, port: 80 }"), "components.a.expose", "Templates.Checker.OnceExposed" },
        { "C3 a project that is not host/repository", Wrap("  a: { project: shop-api }"), "components.a.project", "Templates.Checker.ProjectKey" },
        { "C3 a project with a dot segment", Wrap("  a: { project: acme/.. }"), "components.a.project", "Templates.Checker.ProjectKey" },
        { "C3 a project with a dot host", Wrap("  a: { project: ./repo }"), "components.a.project", "Templates.Checker.ProjectKey" },
        { "C3 a project with three parts", Wrap("  a: { project: a/b/c }"), "components.a.project", "Templates.Checker.ProjectKey" },
        { "C3 neither a project nor an image", Wrap("  a: { port: 80 }"), "components.a", "Templates.Checker.BuildOrImage" },
        { "C3 both a project and an image", Wrap("  a: { project: acme/a, image: \"nginx:1.27\" }"), "components.a", "Templates.Checker.BuildOrImage" },
        { "C4 an image with no tag", Wrap("  a: { image: nginx }"), "components.a.image", "Templates.Checker.Image" },
        { "C4 an image with the tag latest", Wrap("  a: { image: \"nginx:latest\" }"), "components.a.image", "Templates.Checker.Image" },
        { "C4 an image with an empty tag", Wrap("  a: { image: \"nginx:\" }"), "components.a.image", "Templates.Checker.Image" },
        { "C4 a registry port is not a tag", Wrap("  a: { image: \"registry.local:5000/nginx\" }"), "components.a.image", "Templates.Checker.Image" },
        { "C4 a short digest", Wrap("  a: { image: \"nginx@sha256:abc\" }"), "components.a.image", "Templates.Checker.Image" },
        { "C5 privileged mode", Wrap("  a: { image: \"nginx:1.27\", privileged: true }"), "components.a.privileged", "Templates.Checker.UnknownSetting" },
        { "C5 a host path volume", Wrap("  a: { image: \"nginx:1.27\", volumes: [\"/var/run/docker.sock:/var/run/docker.sock\"] }"), "components.a.volumes", "Templates.Checker.UnknownSetting" },
        { "C5 host networking", Wrap("  a: { image: \"nginx:1.27\", network_mode: host }"), "components.a.network_mode", "Templates.Checker.UnknownSetting" },
        { "C5 extra capabilities", Wrap("  a: { image: \"nginx:1.27\", cap_add: [SYS_ADMIN] }"), "components.a.cap_add", "Templates.Checker.UnknownSetting" },
        { "C5 a published host port", Wrap("  a: { image: \"nginx:1.27\", ports: [\"80:80\"] }"), "components.a.ports", "Templates.Checker.UnknownSetting" },
        { "C5 devices", Wrap("  a: { image: \"nginx:1.27\", devices: [\"/dev/sda\"] }"), "components.a.devices", "Templates.Checker.UnknownSetting" },
        { "C5 the host's process space", Wrap("  a: { image: \"nginx:1.27\", pid: host }"), "components.a.pid", "Templates.Checker.UnknownSetting" },
        { "C5 an unknown top-level setting", Wrap("  a: { image: \"nginx:1.27\" }") + "\nservices: {}", "services", "Templates.Checker.UnknownSetting" },
        { "C5 an unknown database setting", Wrap("  a: { image: \"nginx:1.27\" }", "database: { engine: none, host: x }"), "database.host", "Templates.Checker.UnknownSetting" },
        { "C5 a build path that leaves the repository", Wrap("  a: { project: acme/a, context: ../secret }"), "components.a.context", "Templates.Checker.RepoPath" },
        { "C5 an absolute Dockerfile path", Wrap("  a: { project: acme/a, dockerfile: /etc/passwd }"), "components.a.dockerfile", "Templates.Checker.RepoPath" },
        { "C5 a Dockerfile for an image", Wrap("  a: { image: \"nginx:1.27\", dockerfile: Dockerfile }"), "components.a.dockerfile", "Templates.Checker.BuildOnly" },
        { "C6 an unknown placeholder", Wrap("  a: { image: \"nginx:1.27\", env: { X: \"{{host.name}}\" } }"), "components.a.env.X", "Templates.Checker.Placeholder" },
        { "C6 a url of an unknown component", Wrap("  a: { image: \"nginx:1.27\", env: { X: \"{{nope.url}}\" } }"), "components.a.env.X", "Templates.Checker.Placeholder" },
        { "C6 a url of a component that is not exposed", Wrap("  a: { image: \"nginx:1.27\", env: { X: \"{{b.url}}\" } }\n  b: { image: \"nginx:1.27\" }"), "components.a.env.X", "Templates.Checker.Placeholder" },
        { "C6 a connection string without a database", Wrap("  a: { image: \"nginx:1.27\", env: { X: \"{{database.connectionString}}\" } }"), "components.a.env.X", "Templates.Checker.Placeholder" },
        { "C6 a bad secret name", Wrap("  a: { image: \"nginx:1.27\", env: { X: \"{{secret.Bad-Name}}\" } }"), "components.a.env.X", "Templates.Checker.Placeholder" },
        { "C6 an unclosed placeholder", Wrap("  a: { image: \"nginx:1.27\", env: { X: \"{{env\" } }"), "components.a.env.X", "Templates.Checker.Placeholder" },
        { "C6 a cycle of urls", "hostNames: [aa, bb]\n" + Wrap("  a: { image: \"nginx:1.27\", port: 80, expose: true, env: { X: \"{{b.url}}\" } }\n  b: { image: \"nginx:1.27\", port: 80, expose: true, env: { X: \"{{a.url}}\" } }"), "components.a", "Templates.Checker.PlaceholderCycle" },
        { "C7 a memory above the ceiling", Wrap("  a: { image: \"nginx:1.27\", memory: 64g }"), "components.a.memory", "Templates.Checker.MemoryCeiling" },
        { "C7 a memory that is not a size", Wrap("  a: { image: \"nginx:1.27\", memory: lots }"), "components.a.memory", "Templates.Checker.Memory" },
        { "C7 a cpu above the ceiling", Wrap("  a: { image: \"nginx:1.27\", cpu: 16 }"), "components.a.cpu", "Templates.Checker.CpuCeiling" },
        { "C7 a cpu of zero", Wrap("  a: { image: \"nginx:1.27\", cpu: 0 }"), "components.a.cpu", "Templates.Checker.Cpu" },
        { "C8 no database setting", "components:\n  a: { image: \"nginx:1.27\" }", "database", "Templates.Checker.DatabaseRequired" },
        { "C8 an engine the product does not support", Wrap("  a: { image: \"nginx:1.27\" }", "database: { engine: oracle, name: \"x_{{env}}\" }"), "database.engine", "Templates.Checker.DatabaseEngine" },
        { "C8 a database name without {{env}}", Wrap("  a: { image: \"nginx:1.27\" }", "database: { engine: sqlserver, name: shop }"), "database.name", "Templates.Checker.DatabaseNameEnv" },
        { "C8 a database name with a space", Wrap("  a: { image: \"nginx:1.27\" }", "database: { engine: sqlserver, name: \"shop {{env}}\" }"), "database.name", "Templates.Checker.DatabaseNameCharacters" },
        { "C8 a database name with a quote", Wrap("  a: { image: \"nginx:1.27\" }", "database: { engine: sqlserver, name: \"shop'];--{{env}}\" }"), "database.name", "Templates.Checker.DatabaseNameCharacters" },
        { "C8 a database name with a hyphen", Wrap("  a: { image: \"nginx:1.27\" }", "database: { engine: sqlserver, name: \"shop-{{env}}\" }"), "database.name", "Templates.Checker.DatabaseNameCharacters" },
        { "C8 a database name that is missing", Wrap("  a: { image: \"nginx:1.27\" }", "database: { engine: sqlserver }"), "database.name", "Templates.Checker.DatabaseNameRequired" },
        { "C8 a name for no database", Wrap("  a: { image: \"nginx:1.27\" }", "database: { engine: none, name: \"x_{{env}}\" }"), "database.name", "Templates.Checker.DatabaseNameNotAllowed" },
        { "C9 an exposed component and no pool", Wrap("  a: { image: \"nginx:1.27\", port: 80, expose: true }"), "hostNames", "Templates.Checker.HostNamesRequired" },
        { "an exposed component with no port", "hostNames: [aa]\n" + Wrap("  a: { image: \"nginx:1.27\", expose: true }"), "components.a.port", "Templates.Checker.PortRequired" },
        { "a port that is not a number", Wrap("  a: { image: \"nginx:1.27\", port: http }"), "components.a.port", "Templates.Checker.Port" },
        { "a boolean written as yes", Wrap("  a: { image: \"nginx:1.27\", once: yes }"), "components.a.once", "Templates.Checker.Boolean" },
        { "no components", "database: none\ncomponents: {}", "components", "Templates.Checker.ComponentsRequired" },
        { "an environment variable name with a hyphen", Wrap("  a: { image: \"nginx:1.27\", env: { A-B: x } }"), "components.a.env.A-B", "Templates.Checker.EnvironmentName" },
        { "an environment variable name ending with a dot", Wrap("  a: { image: \"nginx:1.27\", env: { A.: x } }"), "components.a.env.A.", "Templates.Checker.EnvironmentName" },
        { "an environment variable name with two dots in a row", Wrap("  a: { image: \"nginx:1.27\", env: { A..B: x } }"), "components.a.env.A..B", "Templates.Checker.EnvironmentName" },
        { "an environment value that is a list", Wrap("  a: { image: \"nginx:1.27\", env: { A: [x] } }"), "components.a.env.A", "Templates.Checker.NotText" },
    };

    [Theory]
    [MemberData(nameof(Refused))]
    [Trait("requirement", "C1-C9")]
    public void A_rule_is_refused_with_the_path_of_the_setting(string rule, string text, string path, string code)
    {
        var result = Check(text, hostNames: text.Contains("hostNames:", System.StringComparison.Ordinal) ? 1 : 0);

        Assert.False(result.IsValid, rule);
        Assert.Null(result.Definition);
        Assert.Contains(result.Errors, e => e.Path == path && e.Code == code);
    }

    [Fact]
    [Trait("requirement", "V1")]
    public void Every_error_is_returned_at_once()
    {
        var text = """
            database: { engine: oracle }
            components:
              Api: { image: nginx, privileged: true, after: nope }
              web: { project: nonsense, env: { X: "{{nope}}" } }
            """;

        var errors = Check(text).Errors;

        Assert.Contains(errors, static e => e.Path == "database.engine");
        Assert.Contains(errors, static e => e.Path == "components.Api" && e.Code == "Templates.Checker.ComponentName");
        Assert.Contains(errors, static e => e.Path == "components.Api.image");
        Assert.Contains(errors, static e => e.Path == "components.Api.privileged");
        Assert.Contains(errors, static e => e.Path == "components.Api.after");
        Assert.Contains(errors, static e => e.Path == "components.web.project");
        Assert.Contains(errors, static e => e.Path == "components.web.env.X");
    }

    [Fact]
    [Trait("requirement", "C5")]
    public void Every_setting_outside_the_language_is_refused_never_ignored()
    {
        var language = TemplateLanguage.Component;
        string[] refused = ["privileged", "volumes", "network_mode", "cap_add", "cap_drop", "ports", "devices", "pid", "ipc", "user", "security_opt", "sysctls", "extra_hosts", "dns", "tmpfs", "restart", "labels", "healthcheck", "depends_on", "container_name", "build", "entrypoint", "working_dir", "environment"];

        foreach (var setting in refused)
        {
            Assert.DoesNotContain(setting, language);
            var result = Check(Wrap($"  a: {{ image: \"nginx:1.27\", {setting}: x }}"));

            Assert.Contains(result.Errors, e => e.Path == $"components.a.{setting}" && e.Code == "Templates.Checker.UnknownSetting");
        }
    }

    public static TheoryData<string, string> Restricted() => new()
    {
        { "an anchor", "database: none\ncomponents:\n  a: &x { image: \"nginx:1.27\" }" },
        { "an alias", "database: none\ncomponents:\n  a: { image: \"nginx:1.27\" }\n  b: *x" },
        { "an alias used as a key", "database: none\ncomponents:\n  a: &x { image: \"nginx:1.27\" }\n  *x : { image: \"nginx:1.28\" }" },
        { "a tag", "database: none\ncomponents:\n  a: !!str { image: \"nginx:1.27\" }" },
        { "a custom tag on a value", "database: none\ncomponents:\n  a: { image: !custom \"nginx:1.27\" }" },
        { "a merge key", "database: none\ncomponents:\n  base: &b { image: \"nginx:1.27\" }\n  a: { <<: *b }" },
        { "a repeated key", "database: none\ncomponents:\n  a: { image: \"nginx:1.27\", image: \"nginx:1.28\" }" },
        { "a repeated component", "database: none\ncomponents:\n  a: { image: \"nginx:1.27\" }\n  a: { image: \"nginx:1.28\" }" },
        { "two documents", "database: none\ncomponents:\n  a: { image: \"nginx:1.27\" }\n---\nx: y" },
        { "a list at the root", "- a\n- b" },
        { "a plain text at the root", "just text" },
        { "an empty text", "" },
        { "text that is not YAML", "database: [none\ncomponents: }" },
    };

    [Theory]
    [MemberData(nameof(Restricted))]
    [Trait("requirement", "C10")]
    public void Yaml_that_is_not_restricted_is_an_error_with_a_path(string what, string text)
    {
        var result = Check(text);

        Assert.False(result.IsValid, what);
        Assert.Null(result.Definition);
        Assert.NotEmpty(result.Errors);
        Assert.All(result.Errors, static e => Assert.StartsWith("Templates.Checker.", e.Code, System.StringComparison.Ordinal));
    }

    [Fact]
    [Trait("requirement", "C10")]
    public void The_codes_of_the_restricted_forms_name_the_form()
    {
        Assert.Contains(Check("database: none\ncomponents:\n  a: &x { image: \"nginx:1.27\" }").Errors, static e => e.Code == "Templates.Checker.Anchor" && e.Path == "components.a");
        Assert.Contains(Check("database: none\ncomponents:\n  a: { image: \"nginx:1.27\" }\n  b: *x").Errors, static e => e.Code == "Templates.Checker.Alias" && e.Path == "components.b");
        Assert.Contains(Check("database: none\ncomponents:\n  a: &x { image: \"nginx:1.27\" }\n  *x : { image: \"nginx:1.28\" }").Errors, static e => e.Code == "Templates.Checker.Alias");
        Assert.Contains(Check("database: none\ncomponents:\n  a: !!str { image: \"nginx:1.27\" }").Errors, static e => e.Code == "Templates.Checker.Tag");
        Assert.Contains(Check("database: none\ncomponents:\n  a: { <<: x }").Errors, static e => e.Code == "Templates.Checker.MergeKey");
        Assert.Contains(Check("database: none\ncomponents:\n  a: { image: \"nginx:1.27\", image: \"nginx:1.28\" }").Errors, static e => e.Code == "Templates.Checker.RepeatedKey" && e.Path == "components.a.image");
    }

    [Fact]
    [Trait("requirement", "C10")]
    public void A_text_longer_than_65000_characters_is_refused_by_characters_not_bytes()
    {
        var filler = new string('x', RestrictedYamlLimit);
        var tooLong = "database: none\ncomponents:\n  a: { image: \"nginx:1.27\", command: " + filler + " }";

        var result = Check(tooLong);

        Assert.Contains(result.Errors, static e => e.Code == "Templates.Checker.TooLong" && e.Path.Length == 0);

        // 64,990 characters of two UTF-16 units each (emoji) are 129,980 units but only 64,990 characters: allowed.
        var emoji = string.Concat(Enumerable.Repeat("\U0001F600", 64_000));
        var text = "# " + emoji + "\ndatabase: none\ncomponents:\n  a: { image: \"nginx:1.27\" }";
        Assert.True(text.Length > 65_000);

        Assert.True(Check(text).IsValid);
    }

    private const int RestrictedYamlLimit = 65_000;

    [Fact]
    [Trait("requirement", "C10")]
    public void A_text_nested_too_deep_is_refused()
    {
        var deep = string.Concat(Enumerable.Repeat("[", 40)) + string.Concat(Enumerable.Repeat("]", 40));

        var result = Check($"database: none\ncomponents:\n  a: {{ image: \"nginx:1.27\", env: {{ A: {deep} }} }}");

        Assert.Contains(result.Errors, static e => e.Code == "Templates.Checker.TooDeep");
    }

    [Fact]
    [Trait("requirement", "C10")]
    public void Every_plain_value_is_text()
    {
        // 'no', '1.0' and '0123' are text: they are refused where a setting wants a boolean or a size, and kept as text elsewhere.
        var text = Wrap("  a: { image: \"nginx:1.27\", once: no, env: { A: no, B: 1.0, C: 0123, D: ~, E: null } }");

        var result = Check(text);

        Assert.Contains(result.Errors, static e => e.Path == "components.a.once" && e.Code == "Templates.Checker.Boolean");

        var ok = Check(Wrap("  a: { image: \"nginx:1.27\", env: { A: no, B: 1.0, C: 0123, D: ~, E: null, F: 'yes' } }"));

        Assert.True(ok.IsValid, string.Join("; ", ok.Errors.Select(static e => e.Message)));
        var values = ok.Definition!.Components[0].Environment.ToDictionary(static e => e.Name, static e => e.ValueTemplate);
        Assert.Equal("no", values["A"]);
        Assert.Equal("1.0", values["B"]);
        Assert.Equal("0123", values["C"]);
        Assert.Equal("~", values["D"]);
        Assert.Equal("null", values["E"]);
        Assert.Equal("yes", values["F"]);
    }

    [Fact]
    [Trait("requirement", "C7")]
    public void The_limits_default_and_the_installation_can_move_the_ceiling()
    {
        var text = Wrap("  a: { image: \"nginx:1.27\", memory: 8g, cpu: 3 }");

        Assert.False(TemplateChecker.Check(text, 0).IsValid);
        var raised = TemplateChecker.Check(text, 0, new CheckerLimits(maxMemoryMb: 16384, maxCpu: 4m));

        Assert.True(raised.IsValid);
        Assert.Equal(8192, raised.Definition!.Components[0].MemoryLimitMb);
        Assert.Equal(3m, raised.Definition.Components[0].CpuLimit);
    }

    [Fact]
    [Trait("requirement", "C7")]
    public void A_size_that_would_overflow_is_above_the_ceiling_not_a_wrapped_number()
    {
        foreach (var size in new[] { "9223372036854775807g", "9007199254740993g", "99999999999999999999m", "4097m", "5g" })
        {
            var result = Check(Wrap($"  a: {{ image: \"nginx:1.27\", memory: {size} }}"));

            Assert.Contains(result.Errors, e => e.Path == "components.a.memory");
        }

        Assert.Equal(4096, Check(Wrap("  a: { image: \"nginx:1.27\", memory: 4g }")).Definition!.Components[0].MemoryLimitMb);
    }

    [Fact]
    [Trait("requirement", "C7")]
    public void Limits_that_contradict_each_other_are_refused_when_made()
    {
        Assert.Throws<System.ArgumentOutOfRangeException>(static () => new CheckerLimits(defaultMemoryMb: 8192, maxMemoryMb: 4096));
        Assert.Throws<System.ArgumentOutOfRangeException>(static () => new CheckerLimits(defaultCpu: 3m, maxCpu: 2m));
        Assert.Throws<System.ArgumentOutOfRangeException>(static () => new CheckerLimits(maxMemoryMb: 0));
    }

    [Fact]
    [Trait("requirement", "C4")]
    public void An_image_with_a_tag_or_a_digest_is_accepted()
    {
        var digest = "nginx@sha256:" + new string('a', 64);
        string[] images = ["nginx:1.27", "ghcr.io/acme/app:v2-rc.1", "registry.local:5000/team/app:3", digest];

        foreach (var image in images)
        {
            var result = Check(Wrap($"  a: {{ image: \"{image}\" }}"));

            Assert.True(result.IsValid, image + ": " + string.Join("; ", result.Errors.Select(static e => e.Message)));
        }
    }

    [Fact]
    [Trait("requirement", "V3")]
    public void The_same_text_gives_the_same_definition()
    {
        var first = Check(WebShop).Definition!;
        var second = Check(WebShop).Definition!;

        Assert.Equal(first.Components.Select(static c => (c.Name, c.Position, c.Kind, c.MemoryLimitMb)), second.Components.Select(static c => (c.Name, c.Position, c.Kind, c.MemoryLimitMb)));
    }

    [Fact]
    [Trait("requirement", "C1")]
    public void A_trailing_newline_is_never_part_of_a_valid_name_size_or_key()
    {
        Assert.False(TemplateChecker.IsComponentName("api\n"));
        Assert.False(TemplatesLimitsHostName("aa\n"));
        Assert.Contains(Check(Wrap("  a: { image: \"nginx:1.27\", env: { \"A\\n\": x } }")).Errors, static e => e.Code == "Templates.Checker.EnvironmentName");
        Assert.Contains(Check(Wrap("  a: { image: \"nginx:1.27\", memory: \"1g\\n\" }")).Errors, static e => e.Code == "Templates.Checker.Memory");
        Assert.Contains(Check(Wrap("  a: { image: \"nginx:1.27\", cpu: \"1\\n\" }")).Errors, static e => e.Code == "Templates.Checker.Cpu");
        Assert.Contains(Check(Wrap("  a: { project: \"acme/a\\n\" }")).Errors, static e => e.Code == "Templates.Checker.ProjectKey");
        Assert.Contains(Check(Wrap("  a: { image: \"nginx:1.27\\n\" }")).Errors, static e => e.Code == "Templates.Checker.Image");
        Assert.Contains(Check(Wrap("  \"api\\n\": { image: \"nginx:1.27\" }")).Errors, static e => e.Code == "Templates.Checker.ComponentName");
    }

    [Fact]
    [Trait("requirement", "C5")]
    public void An_environment_variable_name_may_have_single_dots_inside()
    {
        var result = Check(Wrap("  a: { image: \"nginx:1.27\", env: { ConnectionStrings__Main.Db: x } }"));
        Assert.Empty(result.Errors);
        Assert.Equal("ConnectionStrings__Main.Db", Assert.Single(Assert.Single(result.Definition!.Components).Environment).Name);
    }

    private static bool TemplatesLimitsHostName(string name) => Branchyard.Templates.Application.TemplateLimits.IsHostName(name);

    [Fact]
    [Trait("requirement", "C1")]
    public void The_component_name_rule_is_public_for_the_other_layers()
    {
        List<(string, bool)> cases = [("api", true), ("web-2", true), ("2fa", true), ("-a", false), ("a-", false), ("A", false), ("", false), ("a_b", false)];

        foreach (var (name, expected) in cases)
        {
            Assert.Equal(expected, TemplateChecker.IsComponentName(name));
        }
    }
}
