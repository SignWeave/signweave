using Microsoft.Extensions.Time.Testing;
using SampleBackend.Common;
using SampleBackend.Orders;
using SampleBackend.Restaurants;
using Xunit;

namespace SampleBackend.Tests.Orders;

public sealed class InMemoryOrderStoreTests
{
    private static readonly Guid RestaurantId = Guid.Parse("11111111-1111-1111-1111-111111111111");
    private static readonly Guid PizzaId = Guid.Parse("11111111-1111-1111-1111-000000000001");
    private static readonly Guid PastaId = Guid.Parse("11111111-1111-1111-1111-000000000002");

    private static readonly Address SomeAddress = new("Karl-Marx-Str. 1", null, "Berlin", "12043", "DE");

    private static InMemoryOrderStore CreateStore(out FakeTimeProvider clock)
    {
        clock = new FakeTimeProvider(startDateTime: new DateTimeOffset(2026, 04, 18, 10, 0, 0, TimeSpan.Zero));
        var restaurants = new InMemoryRestaurantStore(SampleBackend.Seeding.SeedData.Restaurants);
        return new InMemoryOrderStore(restaurants, clock);
    }

    [Fact]
    public async Task PlaceAsync_Computes_Total_And_Snapshots_Names_From_Current_Menu()
    {
        var store = CreateStore(out _);

        var request = new PlaceOrderRequest(
            RestaurantId,
            [new OrderItemDraft(PizzaId, 2), new OrderItemDraft(PastaId, 1)],
            SomeAddress,
            new CashPayment());

        var order = await store.PlaceAsync(request, CancellationToken.None);

        Assert.Equal(OrderStatus.Placed, order.Status);
        Assert.Equal(2 * 1290 + 1450, order.TotalCents);

        var pizzaItem = order.Items.Single(i => i.MenuItemId == PizzaId);
        Assert.Equal("Pizza Margherita", pizzaItem.NameSnapshot);
        Assert.Equal(1290, pizzaItem.UnitPriceCents);
    }

    [Fact]
    public async Task PlaceAsync_Throws_When_Restaurant_Unknown()
    {
        var store = CreateStore(out _);

        var request = new PlaceOrderRequest(Guid.NewGuid(), [new OrderItemDraft(PizzaId, 1)], SomeAddress, new CashPayment());

        await Assert.ThrowsAsync<OrderValidationException>(
            () => store.PlaceAsync(request, CancellationToken.None));
    }

    [Fact]
    public async Task PlaceAsync_Throws_When_Item_Unavailable()
    {
        var store = CreateStore(out _);
        var tiramisuId = Guid.Parse("11111111-1111-1111-1111-000000000004"); // IsAvailable=false in seed

        var request = new PlaceOrderRequest(RestaurantId, [new OrderItemDraft(tiramisuId, 1)], SomeAddress, new CashPayment());

        await Assert.ThrowsAsync<OrderValidationException>(
            () => store.PlaceAsync(request, CancellationToken.None));
    }

    [Fact]
    public async Task GetAsync_Returns_Placed_Order()
    {
        var store = CreateStore(out _);
        var request = new PlaceOrderRequest(RestaurantId, [new OrderItemDraft(PizzaId, 1)], SomeAddress, new CashPayment());
        var placed = await store.PlaceAsync(request, CancellationToken.None);

        var fetched = await store.GetAsync(placed.Id, CancellationToken.None);

        Assert.NotNull(fetched);
        Assert.Equal(placed.Id, fetched!.Id);
    }

    [Fact]
    public async Task ListAsync_Returns_Newest_First()
    {
        var store = CreateStore(out var clock);
        var first = await store.PlaceAsync(new PlaceOrderRequest(RestaurantId, [new OrderItemDraft(PizzaId, 1)], SomeAddress, new CashPayment()), CancellationToken.None);
        clock.Advance(TimeSpan.FromMinutes(1));
        var second = await store.PlaceAsync(new PlaceOrderRequest(RestaurantId, [new OrderItemDraft(PastaId, 1)], SomeAddress, new CashPayment()), CancellationToken.None);

        var page = await store.ListAsync(pageSize: 10, cursor: null, CancellationToken.None);

        Assert.Equal(second.Id, page.Items[0].Id);
        Assert.Equal(first.Id, page.Items[1].Id);
    }

    [Fact]
    public async Task UpdateStatusAsync_Sets_DeliveredAt_When_Transitioning_To_Delivered()
    {
        var store = CreateStore(out var clock);
        var placed = await store.PlaceAsync(new PlaceOrderRequest(RestaurantId, [new OrderItemDraft(PizzaId, 1)], SomeAddress, new CashPayment()), CancellationToken.None);
        clock.Advance(TimeSpan.FromMinutes(30));

        var updated = await store.UpdateStatusAsync(placed.Id, OrderStatus.Delivered, CancellationToken.None);

        Assert.NotNull(updated);
        Assert.Equal(OrderStatus.Delivered, updated!.Status);
        Assert.NotNull(updated.DeliveredAt);
    }

    [Fact]
    public async Task UpdateStatusAsync_Leaves_A_Cancelled_Order_Cancelled()
    {
        var store = CreateStore(out _);
        var placed = await store.PlaceAsync(new PlaceOrderRequest(RestaurantId, [new OrderItemDraft(PizzaId, 1)], SomeAddress, new CashPayment()), CancellationToken.None);
        await store.UpdateStatusAsync(placed.Id, OrderStatus.Cancelled, CancellationToken.None);

        // The next step of the simulator, which remembers the order as placed.
        Assert.Null(await store.UpdateStatusAsync(placed.Id, OrderStatus.Accepted, CancellationToken.None));

        Assert.Equal(OrderStatus.Cancelled, (await store.GetAsync(placed.Id, CancellationToken.None))!.Status);
        Assert.Equal(OrderStatus.Cancelled, (await store.UpdateStatusAsync(placed.Id, OrderStatus.Cancelled, CancellationToken.None))!.Status);
    }
}
