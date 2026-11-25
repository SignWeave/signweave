using SignWeave.Tests.Backends;
using Xunit;

namespace SignWeave.Generators.DotNet.Tests.Integration;

/// <summary>
/// #62: the façade's hub connection has the hubs' JSON options (<c>AddJsonProtocol</c>) and its
/// REST client the controllers', so each reads and writes what its server side does
/// (<see cref="SignalRJsonPremiseTests"/>).
/// </summary>
public sealed class HubJsonRoundTripTests
{
    private static readonly Lazy<InlineHubClient> Client = new(() => InlineHubClient.Generate(HubBackends.HubJson));

    [Fact]
    public void The_Hub_Connection_Is_Built_With_The_Hubs_Options()
    {
        Assert.Contains(
            """
                    builder = global::Microsoft.Extensions.DependencyInjection.JsonProtocolDependencyInjectionExtensions.AddJsonProtocol(builder, protocol =>
                    {
                        protocol.PayloadSerializerOptions.PropertyNamingPolicy = global::System.Text.Json.JsonNamingPolicy.SnakeCaseLower;
                        protocol.PayloadSerializerOptions.Converters.Add(new global::System.Text.Json.Serialization.JsonStringEnumConverter(null));
                    });
            """.Replace("\r\n", "\n", StringComparison.Ordinal),
            Client.Value.Facade,
            StringComparison.Ordinal);
    }

    [Fact]
    public void A_Renamed_Member_Of_A_Type_Only_Hubs_Use_Has_The_Hubs_Wire_Name()
    {
        var contracts = Client.Value.Files.Single(f => f.RelativePath == "Contracts.cs").Contents;

        Assert.Contains("[property: global::System.Text.Json.Serialization.JsonPropertyName(\"order_id\")] string Reference", contracts, StringComparison.Ordinal);
        Assert.DoesNotContain(Client.Value.Diagnostics, d => d.Code == "SW4004");
    }

    [Fact]
    public void Without_AddJsonProtocol_The_Connection_Keeps_The_Protocols_Defaults()
    {
        Assert.DoesNotContain("AddJsonProtocol", InlineHubClient.Generate(HubBackends.HubsOnlyJson).Facade, StringComparison.Ordinal);
    }

    [Fact(Timeout = 30_000)]
    public async Task The_Facade_Receives_And_Sends_What_The_Hub_Writes_And_Reads()
    {
        await using var backend = await InlineBackend.HostAsync(HubBackends.HubJson, listen: true);
        await using var facade = Client.Value.Connect(backend);
        var orders = InlineHubClient.Hub(facade, "Orders");
        var changed = InlineHubClient.Next(orders, "OnStatusChanged");

        await orders.SubscribeAsync();
        Assert.Equal("OrderStatus { Reference = o-1, State = Shipped, Note =  }", await changed);

        var state = Enum.Parse(Client.Value.Type("OrderState"), "Placed");
        var echoed = await orders.EchoAsync((dynamic)Activator.CreateInstance(Client.Value.Type("OrderStatus"), "o-2", state, "n")!);
        Assert.Equal("OrderStatus { Reference = o-2, State = Placed, Note = n }", $"{echoed}");
    }

    [Fact(Timeout = 30_000)]
    public async Task A_Facade_Of_A_Backend_With_Hubs_Only_Reads_And_Sends_Its_Payloads()
    {
        var client = InlineHubClient.Generate(HubBackends.HubsOnlyJson);
        await using var backend = await InlineBackend.HostAsync(HubBackends.HubsOnlyJson, listen: true);
        await using var facade = client.Connect(backend);
        var orders = InlineHubClient.Hub(facade, "Orders");
        var changed = InlineHubClient.Next(orders, "OnStatusChanged");

        await orders.SubscribeAsync();
        Assert.Equal("OrderStatus { Reference = o-1, State = Shipped, Note =  }", await changed);

        var state = Enum.Parse(client.Type("OrderState"), "Placed");
        var echoed = await orders.EchoAsync((dynamic)Activator.CreateInstance(client.Type("OrderStatus"), "o-2", state, null)!);
        Assert.Equal("OrderStatus { Reference = o-2, State = Placed, Note =  }", $"{echoed}");
    }
}
