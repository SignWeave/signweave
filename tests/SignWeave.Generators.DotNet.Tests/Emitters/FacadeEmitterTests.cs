using SignWeave.Core.IR;
using SignWeave.Generators.DotNet.Emitters;
using Xunit;

namespace SignWeave.Generators.DotNet.Tests.Emitters;

public sealed class FacadeEmitterTests
{
    private static readonly GeneratorOptions DefaultOptions = new()
    {
        GeneratorVersion = "0.1.0-test",
        RootNamespace = "Test.Generated",
        EmitBanner = false,
    };

    private static Model Model() => new()
    {
        Header = new ModelHeader { GeneratorVersion = "0.1.0-test", SourceProjectName = "SampleBackend" },
        Types = [],
        Hubs =
        [
            new HubContract
            {
                Name = "OrderTracking",
                RoutePath = "/hubs/order-tracking",
                ServerMethods = [],
                ReceiverMethods = [],
                Filter = FilterMetadata.Empty,
            },
        ],
        Rest =
        [
            new RestResource
            {
                Name = "Orders",
                RoutePrefix = "orders",
                Operations = [],
                Filter = FilterMetadata.Empty,
            },
        ],
        Serialization = new SerializationContext
        {
            Rest = new JsonContext { PropertyNaming = NamingConvention.CamelCase, DefaultEnumNaming = NamingConvention.CamelCase },
            SignalR = new JsonContext { PropertyNaming = NamingConvention.CamelCase, DefaultEnumNaming = NamingConvention.CamelCase },
        },
    };

    [Fact]
    public void Emits_File_Under_Facade_Path()
    {
        var file = FacadeEmitter.Emit(Model(), DefaultOptions);
        Assert.Equal("SampleBackendClient.cs", file.RelativePath);
    }

    [Fact]
    public void Emits_Interface_And_Class()
    {
        var file = FacadeEmitter.Emit(Model(), DefaultOptions);

        Assert.Contains("public interface ISampleBackendClient : global::System.IAsyncDisposable", file.Contents);
        Assert.Contains("SampleBackendRestClients Rest { get; }", file.Contents);
        Assert.Contains("SampleBackendHubClients Hubs { get; }", file.Contents);
        Assert.Contains("public sealed class SampleBackendClient : ISampleBackendClient", file.Contents);
    }

    [Fact]
    public void Constructor_Accepts_Options_And_IOptions_Wrapper()
    {
        var file = FacadeEmitter.Emit(Model(), DefaultOptions);

        Assert.Contains("public SampleBackendClient(SampleBackendClientOptions options)", file.Contents);
        Assert.Contains("public SampleBackendClient(global::Microsoft.Extensions.Options.IOptions<SampleBackendClientOptions> options)", file.Contents);
    }

    [Fact]
    public void Emits_Rest_Group_With_Lazy_Sub_Client_Properties()
    {
        var file = FacadeEmitter.Emit(Model(), DefaultOptions);

        Assert.Contains("public sealed class SampleBackendRestClients", file.Contents);
        Assert.Contains("public IOrdersClient Orders", file.Contents);
    }

    [Fact]
    public void Emits_Hubs_Group_With_Lazy_Wrapper_Properties()
    {
        var file = FacadeEmitter.Emit(Model(), DefaultOptions);

        Assert.Contains("public sealed class SampleBackendHubClients", file.Contents);
        Assert.Contains("public IOrderTrackingHubClient OrderTracking", file.Contents);
    }

    [Fact]
    public void Hands_The_AccessTokenProvider_To_The_Rest_Requests()
    {
        var file = FacadeEmitter.Emit(Model(), DefaultOptions);

        Assert.Contains("new RestRequests(_lifetime.ThrowIfEnded, _options.HttpClient is { BaseAddress: null } ? _baseAddress : null, _options.AccessTokenProvider)", file.Contents);
    }

    [Fact]
    public void Builds_HubConnection_With_AccessTokenProvider_Plumbing()
    {
        var file = FacadeEmitter.Emit(Model(), DefaultOptions);

        Assert.Contains("opts.AccessTokenProvider = async () =>", file.Contents);
        Assert.Contains("WithAutomaticReconnect", file.Contents);
    }

    [Fact]
    public void Implements_AsyncDisposable_Disposing_Initialized_Hubs_And_HttpClient()
    {
        var file = FacadeEmitter.Emit(Model(), DefaultOptions);

        Assert.Contains("public async global::System.Threading.Tasks.ValueTask DisposeAsync()", file.Contents);
        // What is disposed is what was handed to the lifetime (#416), not what a Lazy says of itself.
        Assert.Contains("return _lifetime.Keep(client);", file.Contents);
        Assert.Contains("var http = _lifetime.Keep(new global::System.Net.Http.HttpClient(", file.Contents);
        Assert.DoesNotContain("IsValueCreated", file.Contents);
    }

    [Fact]
    public void Dotted_SourceProjectName_Is_Sanitized_Into_A_Valid_CSharp_Identifier()
    {
        var model = Model() with { Header = Model().Header with { SourceProjectName = "MyCompany.Core" } };

        var file = FacadeEmitter.Emit(model, DefaultOptions);

        Assert.Equal("MyCompanyCoreClient.cs", file.RelativePath);
        Assert.Contains("public interface IMyCompanyCoreClient : global::System.IAsyncDisposable", file.Contents);
        Assert.Contains("public sealed class MyCompanyCoreClient : IMyCompanyCoreClient", file.Contents);
        Assert.Contains("public sealed class MyCompanyCoreRestClients", file.Contents);
        Assert.Contains("public sealed class MyCompanyCoreHubClients", file.Contents);
        Assert.DoesNotContain("MyCompany.Core", file.Contents);
    }

    [Fact]
    public void ClientName_Option_Replaces_The_SourceProjectName_Prefix()
    {
        var model = Model() with { Header = Model().Header with { SourceProjectName = "ShopBackend" } };

        var file = FacadeEmitter.Emit(model, DefaultOptions with { ClientName = "Contoso" });

        Assert.Equal("ContosoClient.cs", file.RelativePath);
        Assert.Contains("public interface IContosoClient : global::System.IAsyncDisposable", file.Contents);
        Assert.Contains("public sealed class ContosoClient : IContosoClient", file.Contents);
        Assert.Contains("ContosoClientOptions", file.Contents);
        Assert.Contains("public sealed class ContosoRestClients", file.Contents);
        Assert.Contains("public sealed class ContosoHubClients", file.Contents);
        Assert.DoesNotContain("ShopBackend", file.Contents);
    }
}
