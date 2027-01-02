using SignWeave.Core.IR;
using Xunit;

namespace SignWeave.Build.Tests;

public sealed class TargetRouterTests
{
    private static Model EmptyModel() => new()
    {
        Header = new ModelHeader { GeneratorVersion = "0.1.0-test", SourceProjectName = "Test" },
        Types = [],
        Hubs = [],
        Rest = [],
        Serialization = new SerializationContext
        {
            Rest = new JsonContext { PropertyNaming = NamingConvention.AsWritten, DefaultEnumNaming = NamingConvention.AsWritten },
            SignalR = new JsonContext { PropertyNaming = NamingConvention.AsWritten, DefaultEnumNaming = NamingConvention.AsWritten },
        },
    };

    [Theory]
    [InlineData("typescript")]
    [InlineData("vue")]
    [InlineData("react")]
    [InlineData("dotnet")]
    public void Known_Target_Returns_Non_Null_Files(string target)
    {
        var files = TargetRouter.Route(target, EmptyModel(), new RouteOptions
        {
            SourceProjectName = "Test",
            GeneratorVersion = "0.1.0-test",
            RootNamespace = null,
        });

        Assert.NotNull(files);
    }

    [Fact]
    public void Dotnet_Uses_RootNamespace_And_ClientName_From_RouteOptions()
    {
        var files = TargetRouter.Route("dotnet", EmptyModel(), new RouteOptions
        {
            SourceProjectName = "ShopBackend",
            GeneratorVersion = "0.1.0-test",
            RootNamespace = "Contoso.Client",
            ClientName = "Contoso",
        });

        var facade = Assert.Single(files, f => f.RelativePath == "ContosoClient.cs");
        Assert.Contains("namespace Contoso.Client;", facade.Contents);
        Assert.DoesNotContain(files, f => f.RelativePath.Contains("ShopBackend", StringComparison.Ordinal));
    }

    /// <summary>#319: a project whose name is no namespace.</summary>
    [Fact]
    public void Dotnet_Makes_A_Namespace_Of_The_Project_Name()
    {
        var files = TargetRouter.Route("dotnet", EmptyModel(), new RouteOptions { SourceProjectName = "my-shop", GeneratorVersion = "0.1.0-test" });

        Assert.Contains(files, f => f.Contents.Contains("namespace my_shop.Client", StringComparison.Ordinal));
        Assert.Contains(files, f => f.RelativePath == "my_shop.Client.csproj");
    }

    [Theory]
    [InlineData("Meta.Client", "Yaml.Client", "Meta.Client")]
    [InlineData(null, "Yaml.Client", "Yaml.Client")]
    [InlineData("", "Yaml.Client", "Yaml.Client")]
    [InlineData(null, null, null)]
    public void RootNamespace_Precedence_Is_Metadata_Then_Yaml(string? metadata, string? yaml, string? expected)
    {
        var resolved = DotNetNames.Resolve(metadata, null, new Config.DotNetTargetOptions { RootNamespace = yaml });

        Assert.Equal(expected, resolved.RootNamespace);
    }

    [Theory]
    [InlineData("MetaName", "YamlName", "MetaName")]
    [InlineData(null, "YamlName", "YamlName")]
    [InlineData(" ", "YamlName", "YamlName")]
    [InlineData(null, null, null)]
    public void ClientName_Precedence_Is_Metadata_Then_Yaml(string? metadata, string? yaml, string? expected)
    {
        var resolved = DotNetNames.Resolve(null, metadata, new Config.DotNetTargetOptions { ClientName = yaml });

        Assert.Equal(expected, resolved.ClientName);
    }

    [Theory]
    [InlineData("vue", "composables", true)]
    [InlineData("vue", "composables", false)]
    [InlineData("react", "hooks", true)]
    [InlineData("react", "hooks", false)]
    public void Vue_And_React_Use_RestWrappers_From_RouteOptions(string target, string folder, bool restWrappers)
    {
        var model = EmptyModel() with
        {
            Rest = [new RestResource { Name = "Items", RoutePrefix = "items", Operations = [], Filter = FilterMetadata.Empty }],
        };

        var files = TargetRouter.Route(target, model, new RouteOptions
        {
            SourceProjectName = "Test",
            GeneratorVersion = "0.1.0-test",
            RestWrappers = restWrappers,
        });

        Assert.Equal(restWrappers, files.Any(f => f.RelativePath == $"{folder}/useItemsClient.ts"));
    }

    [Theory]
    [InlineData("vue", true)]
    [InlineData("vue", false)]
    [InlineData("react", true)]
    [InlineData("react", false)]
    public void Vue_And_React_Use_TanStackQuery_From_RouteOptions(string target, bool tanstackQuery)
    {
        // #296, ADR 0041: queries.ts, and its export from client.ts, only with the option.
        var model = EmptyModel() with
        {
            Rest = [new RestResource { Name = "Items", RoutePrefix = "items", Operations = [], Filter = FilterMetadata.Empty }],
        };

        var files = TargetRouter.Route(target, model, new RouteOptions
        {
            SourceProjectName = "Test",
            GeneratorVersion = "0.1.0-test",
            TanStackQuery = tanstackQuery,
        });

        Assert.Equal(tanstackQuery, files.Any(f => f.RelativePath == "queries.ts"));
        Assert.Equal(tanstackQuery, files.Single(f => f.RelativePath == "client.ts").Contents.Contains("export * from \"./queries\";", StringComparison.Ordinal));
    }

    [Fact]
    public void Unknown_Target_Throws()
    {
        var ex = Assert.Throws<ArgumentException>(() =>
            TargetRouter.Route("gibberish", EmptyModel(), new RouteOptions
            {
                SourceProjectName = "Test",
                GeneratorVersion = "0.1.0-test",
                RootNamespace = null,
            }));
        Assert.Contains("gibberish", ex.Message);
    }
}
