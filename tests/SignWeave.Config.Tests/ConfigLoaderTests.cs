using SignWeave.Core.IR;
using Xunit;

namespace SignWeave.Config.Tests;

public sealed class ConfigLoaderTests
{
    [Theory]
    [InlineData("camelCase", NamingConvention.CamelCase)]
    [InlineData("snake_case", NamingConvention.SnakeCase)]
    [InlineData("snakeCase", NamingConvention.SnakeCase)]
    [InlineData("PascalCase", NamingConvention.PascalCase)]
    [InlineData("asWritten", NamingConvention.AsWritten)]
    [InlineData("kebab-case", NamingConvention.KebabCase)]
    [InlineData("SCREAMING_SNAKE_CASE", NamingConvention.ScreamingSnakeCase)]
    // #164: JsonNamingPolicy.KebabCaseUpper, also by the names System.Text.Json has for the policies.
    [InlineData("SCREAMING-KEBAB-CASE", NamingConvention.ScreamingKebabCase)]
    [InlineData("screamingKebabCase", NamingConvention.ScreamingKebabCase)]
    [InlineData("KebabCaseUpper", NamingConvention.ScreamingKebabCase)]
    [InlineData("KebabCaseLower", NamingConvention.KebabCase)]
    [InlineData("SnakeCaseUpper", NamingConvention.ScreamingSnakeCase)]
    [InlineData("SnakeCaseLower", NamingConvention.SnakeCase)]
    public void Parse_Serialization_Rest_PropertyNaming_Resolves_To_NamingConvention(string value, NamingConvention expected)
    {
        var cfg = ConfigLoader.Parse($"serialization:\n  rest:\n    propertyNaming: {value}\n");

        Assert.Equal(value, cfg.Serialization!.Rest!.PropertyNaming);
        Assert.Equal(expected, cfg.Serialization!.Rest!.ResolvePropertyNaming());
    }

    [Fact]
    public void Unset_PropertyNaming_Resolves_To_Null()
    {
        var cfg = ConfigLoader.Parse("serialization:\n  rest:\n    enumNaming: camelCase\n");

        Assert.Null(cfg.Serialization!.Rest!.ResolvePropertyNaming());
    }

    [Fact]
    public void Parse_Rejects_Unrecognised_PropertyNaming_Value()
    {
        const string yaml = "serialization:\n  rest:\n    propertyNaming: bogusCase\n";

        var ex = Assert.Throws<ConfigException>(() => ConfigLoader.Parse(yaml));
        Assert.Contains("propertyNaming", ex.Message);
        Assert.Contains("bogusCase", ex.Message);
    }

    [Fact]
    public void Parse_Rejects_Unrecognised_SignalR_PropertyNaming_Value()
    {
        // The signalR surface override is validated eagerly too — even though only the REST
        // override is consumed downstream — so an invalid value is never silently accepted.
        const string yaml = "serialization:\n  signalR:\n    propertyNaming: bogusCase\n";

        var ex = Assert.Throws<ConfigException>(() => ConfigLoader.Parse(yaml));
        Assert.Contains("propertyNaming", ex.Message);
        Assert.Contains("bogusCase", ex.Message);
    }

    [Theory]
    [InlineData("camelCase", NamingConvention.CamelCase)]
    [InlineData("snake_case", NamingConvention.SnakeCase)]
    [InlineData("PascalCase", NamingConvention.PascalCase)]
    [InlineData("asWritten", NamingConvention.AsWritten)]
    public void Parse_Serialization_Rest_EnumNaming_Resolves_To_NamingConvention(string value, NamingConvention expected)
    {
        var cfg = ConfigLoader.Parse($"serialization:\n  rest:\n    enumNaming: {value}\n");

        Assert.Equal(value, cfg.Serialization!.Rest!.EnumNaming);
        Assert.Equal(expected, cfg.Serialization.Rest.ResolveEnumNaming());
    }

    [Fact]
    public void Unset_EnumNaming_Resolves_To_Null()
    {
        var cfg = ConfigLoader.Parse("serialization:\n  rest:\n    propertyNaming: camelCase\n");

        Assert.Null(cfg.Serialization!.Rest!.ResolveEnumNaming());
    }

    [Fact]
    public void Parse_Rejects_Unrecognised_EnumNaming_Value()
    {
        const string yaml = "serialization:\n  rest:\n    enumNaming: bogusCase\n";

        var ex = Assert.Throws<ConfigException>(() => ConfigLoader.Parse(yaml));
        Assert.Contains("enumNaming", ex.Message);
        Assert.Contains("bogusCase", ex.Message);
    }

    [Theory]
    [InlineData("never", IgnoreCondition.Never)]
    [InlineData("whenWritingNull", IgnoreCondition.WhenWritingNull)]
    [InlineData("WhenWritingDefault", IgnoreCondition.WhenWritingDefault)]
    public void Parse_Serialization_Rest_DefaultIgnoreCondition_Resolves(string value, IgnoreCondition expected)
    {
        var cfg = ConfigLoader.Parse($"serialization:\n  rest:\n    defaultIgnoreCondition: {value}\n");

        Assert.Equal(expected, cfg.Serialization!.Rest!.ResolveDefaultIgnoreCondition());
        Assert.Empty(cfg.Diagnostics);
    }

    [Fact]
    public void Unset_DefaultIgnoreCondition_Resolves_To_Null()
        => Assert.Null(ConfigLoader.Parse("serialization:\n  rest:\n    propertyNaming: camelCase\n").Serialization!.Rest!.ResolveDefaultIgnoreCondition());

    [Theory]
    [InlineData("rest")]
    [InlineData("signalR")]
    public void Parse_Rejects_Unrecognised_DefaultIgnoreCondition_Value(string surface)
    {
        // `always` and the two directional conditions are no default the serializer acts on.
        var ex = Assert.Throws<ConfigException>(() => ConfigLoader.Parse($"serialization:\n  {surface}:\n    defaultIgnoreCondition: always\n"));

        Assert.Contains("defaultIgnoreCondition", ex.Message);
        Assert.Contains("'always'", ex.Message);
        Assert.Contains("never, whenWritingNull, whenWritingDefault", ex.Message);
    }

    [Fact]
    public void Parse_Rejects_Unrecognised_SignalR_EnumNaming_Value()
    {
        // Validated eagerly for symmetry even though not yet consumed downstream — same
        // contract as the SignalR propertyNaming override above.
        const string yaml = "serialization:\n  signalR:\n    enumNaming: bogusCase\n";

        var ex = Assert.Throws<ConfigException>(() => ConfigLoader.Parse(yaml));
        Assert.Contains("enumNaming", ex.Message);
        Assert.Contains("bogusCase", ex.Message);
    }

    [Fact]
    public void Parse_Empty_Yaml_Returns_Empty_Config()
    {
        var cfg = ConfigLoader.Parse("");
        Assert.Null(cfg.SourceProject);
        Assert.Empty(cfg.Targets);
    }

    [Fact]
    public void Parse_Minimal_Yaml_Reads_SourceProject()
    {
        var cfg = ConfigLoader.Parse("sourceProject: Api.csproj\n");
        Assert.Equal("Api.csproj", cfg.SourceProject);
        Assert.Empty(cfg.Targets);
    }

    [Fact]
    public void Parse_Full_Yaml_Populates_All_Sections()
    {
        const string yaml = """
            sourceProject: Api.csproj

            serialization:
              rest:
                propertyNaming: camelCase
                enumNaming: camelCase
              signalR:
                propertyNaming: camelCase
                enumNaming: snakeCase

            targets:
              - name: typescript
                adapter: typescript
                output: ../frontend/src/generated
                include:
                  - "MyApp.Contracts.**"
                exclude:
                  - "MyApp.Internal.**"
              - name: dotnet
                adapter: dotnet
                output: ../MyApp.Client
                options:
                  rootNamespace: MyApp.Client
            """;

        var cfg = ConfigLoader.Parse(yaml);

        Assert.Equal("Api.csproj", cfg.SourceProject);

        Assert.NotNull(cfg.Serialization);
        Assert.NotNull(cfg.Serialization!.Rest);
        Assert.Equal("camelCase", cfg.Serialization.Rest!.PropertyNaming);
        Assert.Equal("snakeCase", cfg.Serialization.SignalR!.EnumNaming);

        Assert.Equal(2, cfg.Targets.Count);

        var ts = cfg.Targets[0];
        Assert.Equal("typescript", ts.Name);
        Assert.Equal("typescript", ts.Adapter);
        Assert.Equal("../frontend/src/generated", ts.Output);
        Assert.Equal(new[] { "MyApp.Contracts.**" }, ts.Include);
        Assert.Equal(new[] { "MyApp.Internal.**" }, ts.Exclude);

        var net = cfg.Targets[1];
        Assert.Equal("dotnet", net.Name);
        Assert.True(net.Options.ContainsKey("rootNamespace"));
    }

    [Fact]
    public void Parse_Rejects_Targets_Without_Name()
    {
        const string yaml = """
            targets:
              - adapter: typescript
            """;

        var ex = Assert.Throws<ConfigException>(() => ConfigLoader.Parse(yaml));
        Assert.Contains("name", ex.Message);
    }

    [Fact]
    public void Parse_Rejects_Duplicate_Target_Names()
    {
        const string yaml = """
            targets:
              - name: typescript
              - name: typescript
            """;

        var ex = Assert.Throws<ConfigException>(() => ConfigLoader.Parse(yaml));
        Assert.Contains("Duplicate", ex.Message);
    }

    [Fact]
    public void Parse_Reports_Unknown_And_Ineffective_Keys_Instead_Of_Ignoring_Them()
    {
        // #48, ADR 0022: unknown keys are SW5001 and ineffective keys SW5002 — warnings, not errors,
        // so --warnings-as-errors or a baseline decide how strict a run is (ADR 0021).
        const string yaml = """
            sourceProject: Api.csproj
            thisDoesNotExistYet: some-value
            """;

        var cfg = ConfigLoader.Parse(yaml);

        Assert.Equal("Api.csproj", cfg.SourceProject);
        Assert.Contains(cfg.Diagnostics, d => d.Code == "SW5001" && d.Subject == "thisDoesNotExistYet");
        Assert.Contains(cfg.Diagnostics, d => d.Code == "SW5002" && d.Subject == "sourceProject");
    }

    [Fact]
    public void An_Ineffective_Key_Is_Said_To_Have_No_Effect_And_No_Version_Is_Promised()
    {
        // #264: the message promised a removal "in 1.0.0-beta.1", a version that had shipped
        // with the key still read. A message says what the key does, not when it goes.
        var cfg = ConfigLoader.Parse("""
            sourceProject: Api.csproj
            targets:
              - name: web
                adapter: vue
                extends: typescript
            """);

        Assert.Equal(
            [
                "sourceProject: 'sourceProject' has no effect: the backend project always comes from --project or the SignWeaveBackend item. Delete it.",
                "targets[web].extends: 'extends' has no effect: Vue and React build on the TypeScript generator internally. Delete it.",
            ],
            cfg.Diagnostics.Where(d => d.Code == "SW5002").Select(d => d.Text).Order(StringComparer.Ordinal));
        Assert.All(cfg.Diagnostics, d => Assert.DoesNotMatch(@"\d+\.\d+\.\d+", d.Message));
    }

    [Fact]
    public void Misspelled_Nested_Key_Gets_A_Did_You_Mean()
    {
        const string yaml = """
            serialization:
              rest:
                enumNamng: camelCase
            """;

        var warning = Assert.Single(ConfigLoader.Parse(yaml).Diagnostics);
        Assert.Equal("SW5001", warning.Code);
        Assert.Equal("serialization.rest.enumNamng", warning.Subject);
        Assert.Contains("'enumNaming'", warning.Message);
    }

    [Fact]
    public void Target_Keys_Are_Checked_Per_Target_And_Named_By_The_Target()
    {
        const string yaml = """
            targets:
              - name: web
                adapter: vue
                exclud:
                  - "MyCompany.Internal.**"
                extends: typescript
              - include:
                  - "MyCompany.**"
                name: mod
                adapter: dotnet
                Exclude: []
            """;

        var diagnostics = ConfigLoader.Parse(yaml).Diagnostics;

        Assert.Contains(diagnostics, d => d.Code == "SW5001" && d.Subject == "targets[web].exclud" && d.Message.Contains("'exclude'"));
        Assert.Contains(diagnostics, d => d.Code == "SW5002" && d.Subject == "targets[web].extends");
        Assert.Contains(diagnostics, d => d.Code == "SW5001" && d.Subject == "targets[mod].Exclude" && d.Message.Contains("'exclude'"));
        Assert.Equal(3, diagnostics.Count);
    }

    [Fact]
    public void A_Valid_Config_Has_No_Diagnostics()
    {
        const string yaml = """
            serialization:
              rest:
                propertyNaming: camelCase
                enumNaming: camelCase
            routeOptions:
              lowercaseUrls: true
            targets:
              - name: dotnet
                adapter: dotnet
                output: ../clients/dotnet
                include: ["MyCompany.**"]
                exclude: []
                options:
                  rootNamespace: MyCompany.Client
            """;

        Assert.Empty(ConfigLoader.Parse(yaml).Diagnostics);
    }

    [Fact]
    public void Parse_RouteOptions_LowercaseUrls_Roundtrips()
    {
        // Verifies that routeOptions.lowercaseUrls deserialises correctly from YAML.
        const string yaml = "routeOptions:\n  lowercaseUrls: true\n";

        var cfg = ConfigLoader.Parse(yaml);

        Assert.NotNull(cfg.RouteOptions);
        Assert.True(cfg.RouteOptions!.LowercaseUrls);
        Assert.False(ConfigLoader.Parse("routeOptions:\n  lowercaseUrls: false\n").RouteOptions!.LowercaseUrls);
    }

    [Fact]
    public void Parse_RouteOptions_Without_LowercaseUrls_Leaves_It_To_The_Source()
    {
        // #361: null, so that the switch is read from the backend's source.
        Assert.Null(ConfigLoader.Parse("routeOptions:\n  suppressAsyncSuffixInActionNames: true\n").RouteOptions!.LowercaseUrls);
    }

    [Fact]
    public void Parse_RouteOptions_SuppressAsyncSuffixInActionNames_Is_Left_To_The_Source_Unless_It_Is_Set()
    {
        // #380: null, so that the switch is read from the backend's source.
        Assert.Null(ConfigLoader.Parse("routeOptions:\n  lowercaseUrls: true\n").RouteOptions!.SuppressAsyncSuffixInActionNames);

        // #57: mirrors MvcOptions.SuppressAsyncSuffixInActionNames.
        var off = ConfigLoader.Parse("routeOptions:\n  suppressAsyncSuffixInActionNames: false\n");
        Assert.False(off.RouteOptions!.SuppressAsyncSuffixInActionNames);
        Assert.Empty(off.Diagnostics);
        Assert.True(ConfigLoader.Parse("routeOptions:\n  suppressAsyncSuffixInActionNames: true\n").RouteOptions!.SuppressAsyncSuffixInActionNames);
    }

    [Fact]
    public void Parse_Malformed_Yaml_Throws_ConfigException()
    {
        const string yaml = "targets:\n  - [unclosed bracket";
        Assert.Throws<ConfigException>(() => ConfigLoader.Parse(yaml));
    }

    [Fact]
    public void Load_Missing_File_Throws_ConfigException()
    {
        var ex = Assert.Throws<ConfigException>(
            () => ConfigLoader.Load("/nonexistent/path/signweave.yaml"));
        Assert.Contains("not found", ex.Message);
    }

    [Fact]
    public void Load_Roundtrips_Through_Disk()
    {
        var tempPath = Path.Combine(Path.GetTempPath(), $"signweave-test-{Guid.NewGuid()}.yaml");
        try
        {
            File.WriteAllText(tempPath, "sourceProject: Api.csproj\n");
            var cfg = ConfigLoader.Load(tempPath);
            Assert.Equal("Api.csproj", cfg.SourceProject);
        }
        finally
        {
            if (File.Exists(tempPath))
                File.Delete(tempPath);
        }
    }

    // GHSA-r5w3-c3gf-w53h: YamlDotNet before 18.1.2 ended the process with a stack overflow here.
    [Theory]
    [InlineData("? &a [*a]\n: x\n")]
    [InlineData("targets:\n  - name: vue\n    options:\n      ? &a [*a]\n      : x\n")]
    public void A_Key_That_Holds_An_Alias_Of_Itself_Is_A_Config_Error(string yaml)
    {
        Assert.Throws<ConfigException>(() => ConfigLoader.Parse(yaml));
    }

    // #426: as a key, an alias before its anchor ended the process with a stack overflow.
    [Theory]
    [InlineData("targets:\n  *late : x\nother: &late y\n", "late", 2, 3)]
    [InlineData("? *late\n: x\nother: &late y\n", "late", 1, 3)]
    [InlineData("sourceProject: *late\nother: &late y\n", "late", 1, 16)]
    [InlineData("exclude:\n  - *Controller\n", "Controller", 2, 5)]
    [InlineData("a: &x 1\n---\n*x : y\nb: &x 2\n", "x", 3, 1)]
    [InlineData("o: &x {? &y {t: *x} : 1, ? *y : 2}\n", "x", 1, 17)]
    public void An_Alias_Without_An_Anchor_Before_It_Is_A_Config_Error_With_Its_Place(string yaml, string alias, int line, int column)
    {
        var ex = Assert.Throws<ConfigException>(() => ConfigLoader.Parse(yaml));
        Assert.Contains($"line {line}, column {column}: the alias '*{alias}'", ex.Message, StringComparison.Ordinal);
        Assert.Contains("in quotes", ex.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void An_Alias_After_Its_Anchor_Is_Read()
    {
        var cfg = ConfigLoader.Parse(
            """
            targets:
              - name: a
                adapter: vue
                include: &shared
                  - "Orders*"
              - name: b
                adapter: vue
                include: *shared
            """);
        Assert.Equal(cfg.Targets[0].Include, cfg.Targets[1].Include);
        Assert.Single(cfg.Targets[1].Include!);
    }
}
