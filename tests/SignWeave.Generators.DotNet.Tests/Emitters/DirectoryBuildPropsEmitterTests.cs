using SignWeave.Core.IR;
using SignWeave.Generators.DotNet.Emitters;
using Xunit;

namespace SignWeave.Generators.DotNet.Tests.Emitters;

public sealed class DirectoryBuildPropsEmitterTests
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
        var file = DirectoryBuildPropsEmitter.Emit(EmptyModel(), DefaultOptions);
        Assert.Equal("Directory.Build.props", file.RelativePath);
    }

    [Fact]
    public void Disables_Central_Package_Management()
    {
        var file = DirectoryBuildPropsEmitter.Emit(EmptyModel(), DefaultOptions);
        Assert.Contains("<ManagePackageVersionsCentrally>false</ManagePackageVersionsCentrally>", file.Contents);
    }

    [Fact]
    public void Emits_A_Valid_Project_Root_Element()
    {
        var file = DirectoryBuildPropsEmitter.Emit(EmptyModel(), DefaultOptions);
        Assert.StartsWith("<Project>", file.Contents);
        Assert.Contains("</Project>", file.Contents);
    }
}
