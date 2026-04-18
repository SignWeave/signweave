using SignWeave.Core.IR;
using Xunit;

namespace SignWeave.Build.Tests;

public sealed class TargetRouterTests
{
    private static Model EmptyModel() => new()
    {
        Header = new ModelHeader { IrVersion = "0.1.0", GeneratorVersion = "0.1.0-test", SourceProjectName = "Test" },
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
            IrVersion = "0.1.0",
            GeneratorVersion = "0.1.0-test",
            RootNamespace = null,
        });

        Assert.NotNull(files);
    }

    [Fact]
    public void Unknown_Target_Throws()
    {
        var ex = Assert.Throws<ArgumentException>(() =>
            TargetRouter.Route("gibberish", EmptyModel(), new RouteOptions
            {
                SourceProjectName = "Test",
                IrVersion = "0.1.0",
                GeneratorVersion = "0.1.0-test",
                RootNamespace = null,
            }));
        Assert.Contains("gibberish", ex.Message);
    }
}
