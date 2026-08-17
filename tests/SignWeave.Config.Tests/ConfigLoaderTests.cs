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
                adapter: SignWeave.Generators.TypeScript
                output: ../frontend/src/generated
                include:
                  - "MyApp.Contracts.**"
                exclude:
                  - "MyApp.Internal.**"
              - name: dotnet
                adapter: SignWeave.Generators.DotNet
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
        Assert.Equal("SignWeave.Generators.TypeScript", ts.Adapter);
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
              - adapter: SignWeave.Generators.TypeScript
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
    public void Parse_Ignores_Unknown_Properties()
    {
        const string yaml = """
            sourceProject: Api.csproj
            thisDoesNotExistYet: some-value
            """;

        var cfg = ConfigLoader.Parse(yaml);
        Assert.Equal("Api.csproj", cfg.SourceProject);
    }

    [Fact]
    public void Parse_RouteOptions_LowercaseUrls_Roundtrips()
    {
        // Verifies that routeOptions.lowercaseUrls deserialises correctly from YAML.
        const string yaml = "routeOptions:\n  lowercaseUrls: true\n";

        var cfg = ConfigLoader.Parse(yaml);

        Assert.NotNull(cfg.RouteOptions);
        Assert.True(cfg.RouteOptions!.LowercaseUrls);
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
}
