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
    public void Every_Version_Floats_By_Default()
    {
        var file = CsprojEmitter.Emit(EmptyModel(), DefaultOptions);

        // #127: a floating version takes the patches of its line without a release of SignWeave.
        Assert.Equal(5, file.Contents.Split("Version=\"8.0.*\"").Length - 1);
    }

    [Fact]
    public void Without_The_Options_The_Project_Is_What_It_Was()
    {
        // #127 adds options; the default output is the project of 1.0.0-beta.2, byte for byte.
        var file = CsprojEmitter.Emit(EmptyModel(), DefaultOptions);

        Assert.Contains("""
              <ItemGroup>
                <PackageReference Include="Microsoft.AspNetCore.SignalR.Client" Version="8.0.*" />
                <!-- Explicit deps for the facade + DI extension. They're transitively pulled
                     by SignalR.Client today, but we don't want to silently break if a future
                     SignalR version drops them or a consumer prunes transitive references. -->
                <PackageReference Include="Microsoft.Extensions.Options" Version="8.0.*" />
            """.Replace("\r\n", "\n", StringComparison.Ordinal), file.Contents, StringComparison.Ordinal);
    }

    [Fact]
    public void A_Version_Of_PackageVersions_Replaces_The_Generators()
    {
        var file = CsprojEmitter.Emit(EmptyModel(), DefaultOptions with
        {
            PackageVersions = new Dictionary<string, string> { ["Microsoft.AspNetCore.SignalR.Client"] = "8.0.11", ["System.Text.Json"] = "[8.0.5]" },
        });

        Assert.Contains("<PackageReference Include=\"Microsoft.AspNetCore.SignalR.Client\" Version=\"8.0.11\" />", file.Contents);
        Assert.Contains("<PackageReference Include=\"System.Text.Json\" Version=\"[8.0.5]\" />", file.Contents);
        Assert.Contains("<PackageReference Include=\"Microsoft.Extensions.Options\" Version=\"8.0.*\" />", file.Contents);
    }

    [Fact]
    public void Central_Package_Management_Names_No_Version_And_Is_Switched_On()
    {
        var options = DefaultOptions with { CentralPackageManagement = true };
        var file = CsprojEmitter.Emit(EmptyModel(), options);
        var props = DirectoryBuildPropsEmitter.Emit(EmptyModel(), options);

        Assert.Contains("<ManagePackageVersionsCentrally>true</ManagePackageVersionsCentrally>", file.Contents);
        Assert.Contains("<PackageReference Include=\"Microsoft.AspNetCore.SignalR.Client\" />", file.Contents);
        Assert.DoesNotContain("Version=", file.Contents, StringComparison.Ordinal);
        Assert.DoesNotContain("ManagePackageVersionsCentrally", props.Contents, StringComparison.Ordinal);
    }

    [Fact]
    public void Every_Package_Config_Takes_A_Version_For_Has_A_Default()
    {
        Assert.Equal(
            SignWeave.Config.DotNetTargetOptions.Packages.Order(StringComparer.Ordinal),
            PackageReferences.Of(EmptyModel(), DefaultOptions).Select(r => r.Id).Distinct().Order(StringComparer.Ordinal));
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
