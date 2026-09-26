using Xunit;

namespace SignWeave.Config.Tests;

public sealed class TargetOptionsTests
{
    [Fact]
    public void Dotnet_RootNamespace_And_ClientName_Are_Exposed_Typed()
    {
        const string yaml = """
            targets:
              - name: dotnet
                options:
                  rootNamespace: Contoso.Client
                  clientName: Contoso
            """;

        var cfg = ConfigLoader.Parse(yaml);
        var options = DotNetTargetOptions.From(cfg.FindTarget("dotnet"));

        Assert.Equal("Contoso.Client", options.RootNamespace);
        Assert.Equal("Contoso", options.ClientName);
    }

    [Fact]
    public void Dotnet_Options_Are_Null_When_Target_Or_Keys_Are_Absent()
    {
        var cfg = ConfigLoader.Parse("targets:\n  - name: dotnet\n");

        Assert.Equal(new DotNetTargetOptions(), DotNetTargetOptions.From(cfg.FindTarget("dotnet")));
        Assert.Equal(new DotNetTargetOptions(), DotNetTargetOptions.From(null));
    }

    [Fact]
    public void FindTarget_Matches_Name_Ordinally()
    {
        var cfg = ConfigLoader.Parse("targets:\n  - name: dotnet\n  - name: typescript\n");

        Assert.Equal("typescript", cfg.FindTarget("typescript")!.Name);
        Assert.Null(cfg.FindTarget("TypeScript"));
    }

    [Theory]
    [InlineData("My-App.Client")]
    [InlineData("1App.Client")]
    [InlineData("MyApp..Client")]
    [InlineData(".MyApp")]
    [InlineData("MyApp.")]
    [InlineData("MyApp.class")]
    [InlineData("\"\"")]
    public void Rejects_Invalid_RootNamespace(string value)
    {
        var yaml = $"targets:\n  - name: dotnet\n    options:\n      rootNamespace: {value}\n";

        var ex = Assert.Throws<ConfigException>(() => ConfigLoader.Parse(yaml));
        Assert.Contains("rootNamespace", ex.Message);
        Assert.Contains("'dotnet'", ex.Message);
    }

    [Theory]
    [InlineData("Contoso.Shop")]
    [InlineData("Contoso-Shop")]
    [InlineData("2Fast")]
    [InlineData("\"\"")]
    public void Rejects_Invalid_ClientName(string value)
    {
        var yaml = $"targets:\n  - name: dotnet\n    options:\n      clientName: {value}\n";

        var ex = Assert.Throws<ConfigException>(() => ConfigLoader.Parse(yaml));
        Assert.Contains("clientName", ex.Message);
    }

    [Theory]
    [InlineData("MyApp.Client")]
    [InlineData("_Internal.V2")]
    [InlineData("MyApp.record.var")] // contextual keywords are legal identifiers
    public void Accepts_Valid_RootNamespace(string value)
    {
        var yaml = $"targets:\n  - name: dotnet\n    options:\n      rootNamespace: {value}\n";

        var cfg = ConfigLoader.Parse(yaml);

        Assert.Equal(value, DotNetTargetOptions.From(cfg.FindTarget("dotnet")).RootNamespace);
    }

    [Fact]
    public void Rejects_Unknown_Option_Key_And_Lists_Known_Keys()
    {
        const string yaml = """
            targets:
              - name: dotnet
                options:
                  rootNamespce: MyApp.Client
            """;

        var ex = Assert.Throws<ConfigException>(() => ConfigLoader.Parse(yaml));
        Assert.Contains("rootNamespce", ex.Message);
        Assert.Contains("rootNamespace", ex.Message);
        Assert.Contains("clientName", ex.Message);
    }

    [Theory]
    [InlineData("typescript")]
    [InlineData("vue")]
    [InlineData("react")]
    public void Rejects_Options_On_Adapters_Without_Options(string target)
    {
        var yaml = $"targets:\n  - name: {target}\n    options:\n      rootNamespace: MyApp.Client\n";

        var ex = Assert.Throws<ConfigException>(() => ConfigLoader.Parse(yaml));
        Assert.Contains($"'{target}'", ex.Message);
        Assert.Contains("no options", ex.Message);
    }

    [Fact]
    public void Rejects_Options_On_Unknown_Target_Name()
    {
        const string yaml = """
            targets:
              - name: dotnet-internal
                options:
                  rootNamespace: MyApp.Client
            """;

        var ex = Assert.Throws<ConfigException>(() => ConfigLoader.Parse(yaml));
        Assert.Contains("dotnet-internal", ex.Message);
        Assert.Contains("not a known adapter", ex.Message);
    }

    [Fact]
    public void Accepts_Unknown_Target_Name_Without_Options()
    {
        var cfg = ConfigLoader.Parse("targets:\n  - name: dotnet-internal\n");

        Assert.Single(cfg.Targets);
    }

    [Fact]
    public void Rejects_Non_String_Option_Value()
    {
        const string yaml = """
            targets:
              - name: dotnet
                options:
                  rootNamespace:
                    nested: value
            """;

        var ex = Assert.Throws<ConfigException>(() => ConfigLoader.Parse(yaml));
        Assert.Contains("rootNamespace", ex.Message);
        Assert.Contains("string", ex.Message);
    }

    [Theory]
    [InlineData("MyApp.Client", true)]
    [InlineData("MyApp", true)]
    [InlineData("MyApp.class", false)]
    [InlineData("My App", false)]
    [InlineData("", false)]
    public void CSharpNames_IsValidNamespace(string value, bool expected)
        => Assert.Equal(expected, CSharpNames.IsValidNamespace(value));

    [Theory]
    [InlineData("Contoso", true)]
    [InlineData("record", true)]
    [InlineData("class", false)]
    [InlineData("Contoso.Shop", false)]
    [InlineData("", false)]
    public void CSharpNames_IsValidIdentifier(string value, bool expected)
        => Assert.Equal(expected, CSharpNames.IsValidIdentifier(value));
}
