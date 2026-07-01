using SignWeave.Core.IR;
using SignWeave.Generators.DotNet.Emitters;
using Xunit;

namespace SignWeave.Generators.DotNet.Tests.Emitters;

public sealed class CsprojEmitterTests
{
    private static readonly GeneratorOptions DefaultOptions = new()
    {
        IrVersion = "0.1.0",
        GeneratorVersion = "0.1.0-test",
        RootNamespace = "MyApp.Client",
        EmitBanner = false,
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
    public void Emits_Csproj_With_RootNamespace_Filename()
    {
        var file = CsprojEmitter.Emit(EmptyModel(), DefaultOptions);
        Assert.Equal("MyApp.Client.csproj", file.RelativePath);
    }

    [Fact]
    public void Targets_NetStandard20_Net80_And_Net100()
    {
        var file = CsprojEmitter.Emit(EmptyModel(), DefaultOptions);
        Assert.Contains("<TargetFrameworks>netstandard2.0;net8.0;net10.0</TargetFrameworks>", file.Contents);
    }

    [Fact]
    public void References_AspNetCore_SignalR_Client_Unconditionally()
    {
        var file = CsprojEmitter.Emit(EmptyModel(), DefaultOptions);
        Assert.Contains("<PackageReference Include=\"Microsoft.AspNetCore.SignalR.Client\" Version=\"8.0.*\" />", file.Contents);
    }

    [Fact]
    public void References_System_Text_Json_Conditionally_For_NetStandard()
    {
        var file = CsprojEmitter.Emit(EmptyModel(), DefaultOptions);
        Assert.Contains("Condition=\"'$(TargetFramework)' == 'netstandard2.0'\"", file.Contents);
        Assert.Contains("<PackageReference Include=\"System.Text.Json\" Version=\"8.0.*\" />", file.Contents);
        Assert.Contains("<PackageReference Include=\"Microsoft.Bcl.AsyncInterfaces\" Version=\"8.0.*\" />", file.Contents);
    }

    [Fact]
    public void Opts_Out_Of_Central_Package_Management_Inheritance()
    {
        var file = CsprojEmitter.Emit(EmptyModel(), DefaultOptions);
        Assert.Contains("<ManagePackageVersionsCentrally>false</ManagePackageVersionsCentrally>", file.Contents);
    }

    [Fact]
    public void Honors_RootNamespace_Option()
    {
        var file = CsprojEmitter.Emit(EmptyModel(), new GeneratorOptions
        {
            IrVersion = "0.1.0",
            GeneratorVersion = "0.1.0-test",
            RootNamespace = "Custom.Ns",
        });

        Assert.Equal("Custom.Ns.csproj", file.RelativePath);
        Assert.Contains("<RootNamespace>Custom.Ns</RootNamespace>", file.Contents);
    }
}
