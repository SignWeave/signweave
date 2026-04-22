using SignWeave.Core.IR;
using SignWeave.Generators.DotNet.Emitters;
using Xunit;

namespace SignWeave.Generators.DotNet.Tests.Emitters;

public sealed class NuGetConfigEmitterTests
{
    private static readonly GeneratorOptions DefaultOptions = new()
    {
        IrVersion = "0.1.0",
        GeneratorVersion = "0.1.0-test",
    };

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

    [Fact]
    public void Emits_File_At_Repo_Root_Relative_Path()
    {
        var file = NuGetConfigEmitter.Emit(EmptyModel(), DefaultOptions);
        Assert.Equal("NuGet.config", file.RelativePath);
    }

    [Fact]
    public void Clears_Inherited_Package_Sources()
    {
        var file = NuGetConfigEmitter.Emit(EmptyModel(), DefaultOptions);
        Assert.Contains("<clear />", file.Contents);
    }

    [Fact]
    public void Pins_Package_Source_To_NuGet_Org()
    {
        var file = NuGetConfigEmitter.Emit(EmptyModel(), DefaultOptions);
        Assert.Contains("https://api.nuget.org/v3/index.json", file.Contents);
    }

    [Fact]
    public void Emits_A_Valid_Configuration_Root_Element()
    {
        var file = NuGetConfigEmitter.Emit(EmptyModel(), DefaultOptions);
        Assert.Contains("<configuration>", file.Contents);
        Assert.Contains("</configuration>", file.Contents);
    }
}
