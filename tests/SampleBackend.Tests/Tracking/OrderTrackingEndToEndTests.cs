using System.Net.Http.Json;
using System.Text.Json;
using System.Text.Json.Serialization;
using Microsoft.AspNetCore.SignalR.Client;
using Microsoft.Extensions.DependencyInjection;
using SampleBackend.Common;
using SampleBackend.Orders;
using Xunit;

namespace SampleBackend.Tests.Tracking;

public sealed class OrderTrackingEndToEndTests : IClassFixture<LiveSimulatorApiFactoryFixture>
{
    private static readonly JsonSerializerOptions Json = CreateJson();
    private static readonly Guid RestaurantId = Guid.Parse("11111111-1111-1111-1111-111111111111");
    private static readonly Guid PizzaId = Guid.Parse("11111111-1111-1111-1111-000000000001");
    private static readonly Address SomeAddress = new("Karl-Marx-Str. 1", null, "Berlin", "12043", "DE");

    private readonly LiveSimulatorApiFactoryFixture _factory;

    public OrderTrackingEndToEndTests(LiveSimulatorApiFactoryFixture factory) => _factory = factory;

    [Fact(Timeout = 30_000)]
    public async Task Placing_An_Order_Pushes_OrderStatusChanged_To_Subscribers()
    {
        var server = _factory.Server;

        await using var connection = new HubConnectionBuilder()
            .WithUrl(
                new Uri(server.BaseAddress, "hubs/order-tracking"),
                o => o.HttpMessageHandlerFactory = _ => server.CreateHandler())
            .AddJsonProtocol(o =>
            {
                o.PayloadSerializerOptions.PropertyNamingPolicy = JsonNamingPolicy.CamelCase;
                o.PayloadSerializerOptions.Converters.Add(new JsonStringEnumConverter(JsonNamingPolicy.CamelCase));
            })
            .Build();

        var received = new TaskCompletionSource<OrderStatus>();
        connection.On<string, OrderStatus, DateTimeOffset>("OrderStatusChanged",
            (_, status, _) => received.TrySetResult(status));

        await connection.StartAsync();

        using var client = _factory.CreateClient();
        var placedResponse = await client.PostAsJsonAsync("/orders",
            new PlaceOrderRequest(RestaurantId, [new OrderItemDraft(PizzaId, 1)], SomeAddress, new CashPayment()),
            Json);
        var placed = await placedResponse.Content.ReadFromJsonAsync<Order>(Json);

        await connection.InvokeAsync("SubscribeToOrder", placed!.Id.ToString());

        var status = await received.Task.WaitAsync(TimeSpan.FromSeconds(20));
        Assert.Equal(OrderStatus.Accepted, status);
    }

    [Fact(Timeout = 30_000)]
    public async Task Cancelling_An_Order_Pushes_OrderCancelled_To_Subscribers()
    {
        var server = _factory.Server;

        await using var connection = new HubConnectionBuilder()
            .WithUrl(
                new Uri(server.BaseAddress, "hubs/order-tracking"),
                o => o.HttpMessageHandlerFactory = _ => server.CreateHandler())
            .AddJsonProtocol(o =>
            {
                o.PayloadSerializerOptions.PropertyNamingPolicy = JsonNamingPolicy.CamelCase;
                o.PayloadSerializerOptions.Converters.Add(new JsonStringEnumConverter(JsonNamingPolicy.CamelCase));
            })
            .Build();

        var received = new TaskCompletionSource<string>();
        connection.On<string, string, DateTimeOffset>("OrderCancelled",
            (_, reason, _) => received.TrySetResult(reason));

        await connection.StartAsync();

        using var client = _factory.CreateClient();
        var placedResponse = await client.PostAsJsonAsync("/orders",
            new PlaceOrderRequest(RestaurantId, [new OrderItemDraft(PizzaId, 1)], SomeAddress, new CashPayment()),
            Json);
        var placed = await placedResponse.Content.ReadFromJsonAsync<Order>(Json);

        await connection.InvokeAsync("SubscribeToOrder", placed!.Id.ToString());

        var cancelResponse = await client.PostAsJsonAsync(
            $"/orders/{placed.Id}/cancel",
            new CancelOrderRequest("changed mind"),
            Json);
        Assert.Equal(System.Net.HttpStatusCode.OK, cancelResponse.StatusCode);

        var reason = await received.Task.WaitAsync(TimeSpan.FromSeconds(20));
        Assert.Equal("changed mind", reason);
    }

    private static JsonSerializerOptions CreateJson()
    {
        var o = new JsonSerializerOptions { PropertyNamingPolicy = JsonNamingPolicy.CamelCase };
        o.Converters.Add(new JsonStringEnumConverter(JsonNamingPolicy.CamelCase));
        return o;
    }
}
