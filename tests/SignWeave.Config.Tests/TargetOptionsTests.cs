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
    [InlineData("rootNamespace: MyApp.Client")]
    [InlineData("restWrappers: false")]
    public void Rejects_Options_On_Adapters_Without_Options(string option)
    {
        var yaml = $"targets:\n  - name: typescript\n    options:\n      {option}\n";

        var ex = Assert.Throws<ConfigException>(() => ConfigLoader.Parse(yaml));
        Assert.Contains("'typescript'", ex.Message);
        Assert.Contains("no options", ex.Message);
    }

    [Theory]
    [InlineData("vue", "false", false)]
    [InlineData("vue", "true", true)]
    [InlineData("react", "false", false)]
    [InlineData("react", "true", true)]
    public void RestWrappers_Is_Exposed_Typed_For_Vue_And_React(string adapter, string value, bool expected)
    {
        // #201: the option leaves the REST composables / hooks out.
        var yaml = $"targets:\n  - name: {adapter}\n    options:\n      restWrappers: {value}\n";

        var cfg = ConfigLoader.Parse(yaml);

        Assert.Equal(expected, WrapperTargetOptions.From(cfg.FindTarget(adapter)).RestWrappers);
    }

    [Fact]
    public void RestWrappers_Defaults_To_True_When_Target_Or_Key_Is_Absent()
    {
        var cfg = ConfigLoader.Parse("targets:\n  - name: vue\n");

        Assert.True(WrapperTargetOptions.From(cfg.FindTarget("vue")).RestWrappers);
        Assert.True(WrapperTargetOptions.From(null).RestWrappers);
    }

    [Fact]
    public void RestWrappers_Of_A_Consumer_Is_Checked_And_Read_Through_Its_Adapter()
    {
        var cfg = ConfigLoader.Parse("targets:\n  - name: web\n    adapter: react\n    options:\n      restWrappers: false\n");

        Assert.False(WrapperTargetOptions.From(cfg.FindTarget("web")).RestWrappers);
    }

    [Theory]
    [InlineData("vue", "no")]
    [InlineData("vue", "0")]
    [InlineData("react", "False")]
    [InlineData("react", "\"\"")]
    public void Rejects_A_RestWrappers_Value_That_Is_Not_True_Or_False(string adapter, string value)
    {
        var yaml = $"targets:\n  - name: {adapter}\n    options:\n      restWrappers: {value}\n";

        var ex = Assert.Throws<ConfigException>(() => ConfigLoader.Parse(yaml));
        Assert.Contains("restWrappers", ex.Message);
        Assert.Contains($"'{adapter}'", ex.Message);
        Assert.Contains("true or false", ex.Message);
    }

    [Theory]
    [InlineData("vue")]
    [InlineData("react")]
    public void Rejects_A_RestWrappers_Value_That_Is_A_Mapping(string adapter)
    {
        var yaml = $"targets:\n  - name: {adapter}\n    options:\n      restWrappers:\n        nested: value\n";

        var ex = Assert.Throws<ConfigException>(() => ConfigLoader.Parse(yaml));
        Assert.Contains("restWrappers", ex.Message);
    }

    [Theory]
    [InlineData("vue")]
    [InlineData("react")]
    public void Rejects_Unknown_Option_On_Vue_And_React_And_Lists_RestWrappers(string adapter)
    {
        var yaml = $"targets:\n  - name: {adapter}\n    options:\n      restWrapers: false\n";

        var ex = Assert.Throws<ConfigException>(() => ConfigLoader.Parse(yaml));
        Assert.Contains("restWrapers", ex.Message);
        Assert.Contains($"Known options for the {adapter} adapter: restWrappers", ex.Message);
    }

    [Theory]
    [InlineData("vue", "false", false)]
    [InlineData("vue", "true", true)]
    [InlineData("react", "false", false)]
    [InlineData("react", "true", true)]
    public void TanStackQuery_Is_Exposed_Typed_For_Vue_And_React(string adapter, string value, bool expected)
    {
        // #296, ADR 0041: the option adds queries.ts.
        var cfg = ConfigLoader.Parse($"targets:\n  - name: {adapter}\n    options:\n      tanstackQuery: {value}\n");

        Assert.Equal(expected, WrapperTargetOptions.From(cfg.FindTarget(adapter)).TanStackQuery);
        Assert.True(WrapperTargetOptions.From(cfg.FindTarget(adapter)).RestWrappers);
    }

    [Fact]
    public void TanStackQuery_Defaults_To_False_When_Target_Or_Key_Is_Absent()
    {
        var cfg = ConfigLoader.Parse("targets:\n  - name: vue\n    options:\n      restWrappers: false\n");

        Assert.False(WrapperTargetOptions.From(cfg.FindTarget("vue")).TanStackQuery);
        Assert.False(WrapperTargetOptions.From(null).TanStackQuery);
    }

    [Fact]
    public void TanStackQuery_Of_A_Consumer_Is_Read_Through_Its_Adapter()
    {
        var cfg = ConfigLoader.Parse("targets:\n  - name: web\n    adapter: vue\n    options:\n      tanstackQuery: true\n");

        Assert.True(WrapperTargetOptions.From(cfg.FindTarget("web")).TanStackQuery);
    }

    [Theory]
    [InlineData("vue", "yes")]
    [InlineData("react", "1")]
    public void Rejects_A_TanStackQuery_Value_That_Is_Not_True_Or_False(string adapter, string value)
    {
        var ex = Assert.Throws<ConfigException>(() => ConfigLoader.Parse($"targets:\n  - name: {adapter}\n    options:\n      tanstackQuery: {value}\n"));

        Assert.Contains("tanstackQuery", ex.Message);
        Assert.Contains("true or false", ex.Message);
    }

    [Theory]
    [InlineData("typescript", "takes no options")]
    [InlineData("dotnet", "unknown option 'tanstackQuery'")]
    public void Rejects_TanStackQuery_On_The_Adapters_Without_A_Framework(string adapter, string message)
    {
        // The plain TypeScript target has no framework package to import queryOptions from.
        var ex = Assert.Throws<ConfigException>(() => ConfigLoader.Parse($"targets:\n  - name: {adapter}\n    options:\n      tanstackQuery: true\n"));

        Assert.Contains(message, ex.Message);
    }

    [Theory]
    [InlineData("vue")]
    [InlineData("react")]
    public void The_Known_Options_Of_Vue_And_React_Name_TanStackQuery(string adapter)
    {
        var ex = Assert.Throws<ConfigException>(() => ConfigLoader.Parse($"targets:\n  - name: {adapter}\n    options:\n      tanstack: true\n"));

        Assert.Contains($"Known options for the {adapter} adapter: restWrappers, tanstackQuery.", ex.Message);
    }

    [Fact]
    public void Rejects_RestWrappers_On_The_Dotnet_Adapter()
    {
        var ex = Assert.Throws<ConfigException>(
            () => ConfigLoader.Parse("targets:\n  - name: dotnet\n    options:\n      restWrappers: false\n"));
        Assert.Contains("unknown option 'restWrappers'", ex.Message);
    }

    [Fact]
    public void Options_Of_A_Consumer_Are_Checked_Against_Its_Adapter()
    {
        const string yaml = """
            targets:
              - name: dotnet-internal
                adapter: dotnet
                options:
                  rootNamespac: MyApp.Client
            """;

        var ex = Assert.Throws<ConfigException>(() => ConfigLoader.Parse(yaml));
        Assert.Contains("'dotnet-internal'", ex.Message);
        Assert.Contains("Known options for the dotnet adapter", ex.Message);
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
        Assert.Contains("no single value", ex.Message);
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

    /// <summary>#319: the default is the project's name wherever that is a namespace, and becomes one otherwise.</summary>
    [Theory]
    [InlineData("Shop", "Shop.Client")]
    [InlineData("MyCompany.Shop_Api", "MyCompany.Shop_Api.Client")]
    [InlineData("record", "record.Client")]
    [InlineData("Überblick", "Überblick.Client")]
    [InlineData("my-shop", "my_shop.Client")]
    [InlineData("My Shop.Api-v2", "My_Shop.Api_v2.Client")]
    [InlineData("2nd.Shop", "_2nd.Shop.Client")]
    [InlineData("new.shop", "_new.shop.Client")]
    [InlineData("Shop..Api", "Shop._.Api.Client")]
    public void The_Default_Root_Namespace_Is_A_Namespace(string project, string expected)
    {
        Assert.Equal(expected, DotNetTargetOptions.DefaultRootNamespace(project));
        Assert.True(CSharpNames.IsValidNamespace(expected));
    }
}
