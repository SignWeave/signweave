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
}
