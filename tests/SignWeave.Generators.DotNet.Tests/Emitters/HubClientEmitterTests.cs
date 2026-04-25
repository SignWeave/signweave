using SignWeave.Core.IR;
using SignWeave.Generators.DotNet.Emitters;
using Xunit;

namespace SignWeave.Generators.DotNet.Tests.Emitters;

public sealed class HubClientEmitterTests
{
    private static readonly GeneratorOptions DefaultOptions = new()
    {
        IrVersion = "0.1.0",
        GeneratorVersion = "0.1.0-test",
        RootNamespace = "Test.Generated",
        EmitBanner = false,
    };

    private static Model BuildModel(params HubContract[] hubs) => new()
    {
        Header = new ModelHeader { IrVersion = "0.1.0", GeneratorVersion = "0.1.0-test", SourceProjectName = "Test" },
        Types = [],
        Hubs = hubs,
        Rest = [],
        Serialization = new SerializationContext
        {
            Rest = new JsonContext { PropertyNaming = NamingConvention.CamelCase, DefaultEnumNaming = NamingConvention.CamelCase },
            SignalR = new JsonContext { PropertyNaming = NamingConvention.CamelCase, DefaultEnumNaming = NamingConvention.CamelCase },
        },
    };

    [Fact]
    public void Emits_File_At_Hubs_Path()
    {
        var file = HubClientEmitter.Emit(BuildModel(), DefaultOptions);
        Assert.Equal("Hubs/HubClients.cs", file.RelativePath);
    }

    [Fact]
    public void Wraps_Output_In_Hubs_Subnamespace_With_Contracts_Using()
    {
        var file = HubClientEmitter.Emit(BuildModel(), DefaultOptions);
        Assert.Contains("namespace Test.Generated.Hubs;", file.Contents);
        Assert.Contains("using Test.Generated.Contracts;", file.Contents);
    }

    [Fact]
    public void Emits_Interface_With_Server_And_Receiver_Methods()
    {
        var hub = new HubContract
        {
            Name = "OrderTracking",
            RoutePath = "/hubs/order-tracking",
            ServerMethods =
            [
                new HubMethod
                {
                    Name = "SubscribeToOrder",
                    Parameters = [new HubParameter { Name = "orderId", Type = new PrimitiveRef(PrimitiveKind.String), IsRequired = true }],
                    ReturnType = null,
                    Filter = FilterMetadata.Empty,
                },
            ],
            ReceiverMethods =
            [
                new HubMethod
                {
                    Name = "OrderStatusChanged",
                    Parameters =
                    [
                        new HubParameter { Name = "orderId", Type = new PrimitiveRef(PrimitiveKind.String), IsRequired = true },
                        new HubParameter { Name = "newStatus", Type = new NamedTypeRef { Target = new TypeId("Test.OrderStatus") }, IsRequired = true },
                        new HubParameter { Name = "at", Type = new PrimitiveRef(PrimitiveKind.DateTimeOffset), IsRequired = true },
                    ],
                    ReturnType = null,
                    Filter = FilterMetadata.Empty,
                },
            ],
            Filter = FilterMetadata.Empty,
        };

        var file = HubClientEmitter.Emit(BuildModel(hub), DefaultOptions);

        Assert.Contains("public interface IOrderTrackingHubClient", file.Contents);
        Assert.Contains("global::System.Threading.Tasks.Task SubscribeToOrderAsync(string orderId, global::System.Threading.CancellationToken ct = default);", file.Contents);
        Assert.Contains("global::System.IDisposable OnOrderStatusChanged(global::System.Action<string, OrderStatus, global::System.DateTimeOffset> handler);", file.Contents);
    }

    [Fact]
    public void Emits_Class_That_Wraps_HubConnection_And_Calls_InvokeAsync()
    {
        var hub = new HubContract
        {
            Name = "Ping",
            RoutePath = "/hubs/ping",
            ServerMethods =
            [
                new HubMethod
                {
                    Name = "DoPing",
                    Parameters = [],
                    ReturnType = null,
                    Filter = FilterMetadata.Empty,
                },
            ],
            ReceiverMethods = [],
            Filter = FilterMetadata.Empty,
        };

        var file = HubClientEmitter.Emit(BuildModel(hub), DefaultOptions);

        Assert.Contains("public sealed class PingHubClient : IPingHubClient", file.Contents);
        Assert.Contains("private readonly global::Microsoft.AspNetCore.SignalR.Client.HubConnection _connection;", file.Contents);
        Assert.Contains("=> _connection.InvokeAsync(\"DoPing\", ct);", file.Contents);
    }

    [Fact]
    public void Emits_Typed_InvokeAsync_When_Server_Method_Has_Return_Type()
    {
        var hub = new HubContract
        {
            Name = "Counter",
            RoutePath = "/hubs/counter",
            ServerMethods =
            [
                new HubMethod
                {
                    Name = "Get",
                    Parameters = [],
                    ReturnType = new PrimitiveRef(PrimitiveKind.Int32),
                    Filter = FilterMetadata.Empty,
                },
            ],
            ReceiverMethods = [],
            Filter = FilterMetadata.Empty,
        };

        var file = HubClientEmitter.Emit(BuildModel(hub), DefaultOptions);

        Assert.Contains("global::System.Threading.Tasks.Task<int> GetAsync(", file.Contents);
        Assert.Contains("=> _connection.InvokeAsync<int>(\"Get\", ct);", file.Contents);
    }

    [Fact]
    public void Emits_Receiver_Method_That_Returns_IDisposable_From_Connection_On()
    {
        var hub = new HubContract
        {
            Name = "Chat",
            RoutePath = "/hubs/chat",
            ServerMethods = [],
            ReceiverMethods =
            [
                new HubMethod
                {
                    Name = "Message",
                    Parameters = [new HubParameter { Name = "text", Type = new PrimitiveRef(PrimitiveKind.String), IsRequired = true }],
                    ReturnType = null,
                    Filter = FilterMetadata.Empty,
                },
            ],
            Filter = FilterMetadata.Empty,
        };

        var file = HubClientEmitter.Emit(BuildModel(hub), DefaultOptions);

        Assert.Contains("public global::System.IDisposable OnMessage(global::System.Action<string> handler)", file.Contents);
        Assert.Contains("=> _connection.On<string>(\"Message\", handler);", file.Contents);
    }

    [Fact]
    public void Hub_Client_Does_Not_Expose_Public_HubConnection_Property()
    {
        var hub = new HubContract
        {
            Name = "Ping",
            RoutePath = "/hubs/ping",
            ServerMethods = [],
            ReceiverMethods = [],
            Filter = FilterMetadata.Empty,
        };

        var file = HubClientEmitter.Emit(BuildModel(hub), DefaultOptions);

        Assert.DoesNotContain("public global::Microsoft.AspNetCore.SignalR.Client.HubConnection Connection", file.Contents);
        Assert.DoesNotContain("Connection => _connection", file.Contents);
    }
}
