using SignWeave.Core.IR;
using SignWeave.Generators.DotNet.Emitters;
using Xunit;

namespace SignWeave.Generators.DotNet.Tests.Emitters;

public sealed class DiExtensionsEmitterTests
{
    private static readonly GeneratorOptions DefaultOptions = new()
    {
        IrVersion = "0.1.0",
        GeneratorVersion = "0.1.0-test",
        RootNamespace = "Test.Generated",
        EmitBanner = false,
    };

    private static Model Model() => new()
    {
        Header = new ModelHeader { IrVersion = "0.1.0", GeneratorVersion = "0.1.0-test", SourceProjectName = "SampleBackend" },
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
    public void Emits_File_Under_Extensions_Path()
    {
        var file = DiExtensionsEmitter.Emit(Model(), DefaultOptions);
        Assert.Equal("Extensions/SampleBackendClientServiceCollectionExtensions.cs", file.RelativePath);
    }

    [Fact]
    public void Emits_AddSampleBackendClient_Extension_Registered_As_Singleton()
    {
        var file = DiExtensionsEmitter.Emit(Model(), DefaultOptions);

        Assert.Contains("public static class SampleBackendClientServiceCollectionExtensions", file.Contents);
        Assert.Contains("public static global::Microsoft.Extensions.DependencyInjection.IServiceCollection AddSampleBackendClient(", file.Contents);
        Assert.Contains("global::System.Action<SampleBackendClientOptions> configure", file.Contents);
        Assert.Contains("services.Configure(configure);", file.Contents);
        Assert.Contains("services.AddSingleton<SampleBackendClient>();", file.Contents);
        Assert.Contains("services.AddSingleton<ISampleBackendClient>(sp => sp.GetRequiredService<SampleBackendClient>());", file.Contents);
    }

    [Fact]
    public void Dotted_SourceProjectName_Is_Sanitized_Into_A_Valid_CSharp_Identifier()
    {
        var model = Model() with { Header = Model().Header with { SourceProjectName = "MyCompany.Core" } };

        var file = DiExtensionsEmitter.Emit(model, DefaultOptions);

        Assert.Equal("Extensions/MyCompanyCoreClientServiceCollectionExtensions.cs", file.RelativePath);
        Assert.Contains("public static class MyCompanyCoreClientServiceCollectionExtensions", file.Contents);
        Assert.Contains("public static global::Microsoft.Extensions.DependencyInjection.IServiceCollection AddMyCompanyCoreClient(", file.Contents);
        Assert.DoesNotContain("MyCompany.Core", file.Contents);
    }

    [Fact]
    public void ClientName_Option_Replaces_The_SourceProjectName_Prefix()
    {
        var model = Model() with { Header = Model().Header with { SourceProjectName = "ShopBackend" } };

        var file = DiExtensionsEmitter.Emit(model, DefaultOptions with { ClientName = "Contoso" });

        Assert.Equal("Extensions/ContosoClientServiceCollectionExtensions.cs", file.RelativePath);
        Assert.Contains("public static class ContosoClientServiceCollectionExtensions", file.Contents);
        Assert.Contains("IServiceCollection AddContosoClient(", file.Contents);
        Assert.Contains("global::System.Action<ContosoClientOptions> configure", file.Contents);
        Assert.Contains("services.AddSingleton<IContosoClient>", file.Contents);
        Assert.DoesNotContain("ShopBackend", file.Contents);
    }
}
