using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using System.Text.Json.Serialization;
using Microsoft.Extensions.DependencyInjection;
using SampleBackend.Common;
using SampleBackend.Orders;
using Xunit;

namespace SampleBackend.Tests.Orders;

public sealed class OrdersEndpointsTests : IClassFixture<ApiFactoryFixture>
{
    private static readonly JsonSerializerOptions Json = CreateOptions();

    private static readonly Guid RestaurantId = Guid.Parse("11111111-1111-1111-1111-111111111111");
    private static readonly Guid PizzaId = Guid.Parse("11111111-1111-1111-1111-000000000001");
    private static readonly Address SomeAddress = new("Karl-Marx-Str. 1", null, "Berlin", "12043", "DE");

    private readonly ApiFactoryFixture _factory;

    public OrdersEndpointsTests(ApiFactoryFixture factory) => _factory = factory;

    [Fact]
    public async Task Place_Returns_Order_With_Total_And_Snapshot()
    {
        using var client = _factory.CreateClient();
        var request = new PlaceOrderRequest(
            RestaurantId,
            [new OrderItemDraft(PizzaId, 2)],
            SomeAddress,
            new CardPayment("VISA", "4242"));

        var response = await client.PostAsJsonAsync("/orders", request, Json);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);

        var order = await response.Content.ReadFromJsonAsync<Order>(Json);
        Assert.NotNull(order);
        Assert.Equal(2 * 1290, order!.TotalCents);
        Assert.Equal("Pizza Margherita", order.Items[0].NameSnapshot);
        Assert.IsType<CardPayment>(order.Payment);
    }

    [Fact]
    public async Task Place_Returns_400_For_Unknown_Menu_Item()
    {
        using var client = _factory.CreateClient();
        var request = new PlaceOrderRequest(
            RestaurantId,
            [new OrderItemDraft(Guid.NewGuid(), 1)],
            SomeAddress,
            new CashPayment());

        var response = await client.PostAsJsonAsync("/orders", request, Json);

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
    }

    [Fact]
    public async Task Get_Returns_404_For_Unknown_Id()
    {
        using var client = _factory.CreateClient();

        var response = await client.GetAsync($"/orders/{Guid.NewGuid()}");

        Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
    }

    [Fact]
    public async Task List_Returns_Newest_Order_First()
    {
        using var client = _factory.CreateClient();
        await client.PostAsJsonAsync("/orders", new PlaceOrderRequest(RestaurantId, [new OrderItemDraft(PizzaId, 1)], SomeAddress, new CashPayment()), Json);
        var second = await (await client.PostAsJsonAsync("/orders", new PlaceOrderRequest(RestaurantId, [new OrderItemDraft(PizzaId, 1)], SomeAddress, new CashPayment()), Json))
            .Content.ReadFromJsonAsync<Order>(Json);

        var page = await client.GetFromJsonAsync<Page<Order>>("/orders?pageSize=10", Json);

        Assert.NotNull(page);
        Assert.True(page!.Items.Count >= 2);
        Assert.Equal(second!.Id, page.Items[0].Id);
    }

    [Fact]
    public async Task Cancel_From_Placed_Returns_Order_With_Cancelled_Status()
    {
        using var client = _factory.CreateClient();
        var placed = await (await client.PostAsJsonAsync("/orders",
            new PlaceOrderRequest(RestaurantId, [new OrderItemDraft(PizzaId, 1)], SomeAddress, new CashPayment()), Json))
            .Content.ReadFromJsonAsync<Order>(Json);

        var response = await client.PostAsJsonAsync($"/orders/{placed!.Id}/cancel", new CancelOrderRequest("Customer changed mind"), Json);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);

        var cancelled = await response.Content.ReadFromJsonAsync<Order>(Json);
        Assert.Equal(OrderStatus.Cancelled, cancelled!.Status);
    }

    [Fact]
    public async Task Cancel_From_OutForDelivery_Returns_400()
    {
        using var client = _factory.CreateClient();
        // Push the order through to OutForDelivery using the IOrderStore directly via DI scope.
        using var scope = _factory.Services.CreateScope();
        var store = scope.ServiceProvider.GetRequiredService<IOrderStore>();
        var placed = await store.PlaceAsync(
            new PlaceOrderRequest(RestaurantId, [new OrderItemDraft(PizzaId, 1)], SomeAddress, new CashPayment()),
            CancellationToken.None);
        await store.UpdateStatusAsync(placed.Id, OrderStatus.OutForDelivery, CancellationToken.None);

        var response = await client.PostAsJsonAsync($"/orders/{placed.Id}/cancel", new CancelOrderRequest("too late"), Json);

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
    }

    private static JsonSerializerOptions CreateOptions()
    {
        var o = new JsonSerializerOptions { PropertyNamingPolicy = JsonNamingPolicy.CamelCase };
        o.Converters.Add(new JsonStringEnumConverter(JsonNamingPolicy.CamelCase));
        return o;
    }
}
