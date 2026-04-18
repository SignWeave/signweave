using SignWeave.Core.IR;
using SignWeave.Generators.TypeScript.Emitters;

namespace SignWeave.Generators.TypeScript.Tests.Emitters;

public sealed class HubClientEmitterTests
{
    private static GeneratorOptions DefaultOptions => new()
    {
        IrVersion = "0.1.0",
        GeneratorVersion = "0.1.0-test",
        EmitBanner = false,
    };

    private static Model BuildModel(params HubContract[] hubs)
        => new()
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
    public void Emits_File_With_HubConnection_Import_And_Unsubscribe_Type()
    {
        var hub = new HubContract { Name = "Bare", RoutePath = "/hubs/bare", ServerMethods = [], ReceiverMethods = [], Filter = FilterMetadata.Empty };

        var file = HubClientEmitter.Emit(BuildModel(hub), DefaultOptions);

        Assert.Equal("hub-client.ts", file.RelativePath);
        Assert.Contains("import type { HubConnection } from \"@microsoft/signalr\";", file.Contents);
        Assert.Contains("export type Unsubscribe = () => void;", file.Contents);
    }

    [Fact]
    public void Emits_Interface_With_Server_Method_Signatures()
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
            ReceiverMethods = [],
            Filter = FilterMetadata.Empty,
        };

        var file = HubClientEmitter.Emit(BuildModel(hub), DefaultOptions);

        Assert.Contains("export interface OrderTrackingHubClient {", file.Contents);
        Assert.Contains("subscribeToOrder(orderId: string): Promise<void>;", file.Contents);
    }

    [Fact]
    public void Emits_Interface_With_Receiver_Method_Subscriptions_Returning_Unsubscribe()
    {
        var hub = new HubContract
        {
            Name = "OrderTracking",
            RoutePath = "/hubs/order-tracking",
            ServerMethods = [],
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

        Assert.Contains("onOrderStatusChanged(handler: (orderId: string, newStatus: OrderStatus, at: string) => void): Unsubscribe;", file.Contents);
    }

    [Fact]
    public void Emits_Factory_That_Calls_Connection_Invoke_For_Server_Methods()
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

        Assert.Contains("export function createPingHubClient(connection: HubConnection): PingHubClient {", file.Contents);
        Assert.Contains("return connection.invoke(\"DoPing\");", file.Contents);
    }

    [Fact]
    public void Emits_Typed_Invoke_When_Server_Method_Has_Return_Type()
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

        Assert.Contains("get(): Promise<number>;", file.Contents);
        Assert.Contains("return connection.invoke<number>(\"Get\");", file.Contents);
    }

    [Fact]
    public void Emits_Receiver_Factory_With_Wrapper_That_Returns_An_Unsubscribe()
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

        Assert.Contains("connection.on(\"Message\"", file.Contents);
        Assert.Contains("return () => connection.off(\"Message\"", file.Contents);
    }
}
