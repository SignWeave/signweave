using Microsoft.AspNetCore.SignalR.Client;
using Xunit;

namespace SampleBackend.Tests.Tracking;

public sealed class OrderTrackingHubSubscribeTests : IClassFixture<ApiFactoryFixture>
{
    private readonly ApiFactoryFixture _factory;

    public OrderTrackingHubSubscribeTests(ApiFactoryFixture factory) => _factory = factory;

    [Fact]
    public async Task Client_Can_Connect_And_Subscribe_To_Order()
    {
        var server = _factory.Server;

        await using var connection = new HubConnectionBuilder()
            .WithUrl(
                new Uri(server.BaseAddress, "hubs/order-tracking"),
                o => o.HttpMessageHandlerFactory = _ => server.CreateHandler())
            .Build();

        await connection.StartAsync();
        await connection.InvokeAsync("SubscribeToOrder", Guid.NewGuid().ToString());
        await connection.InvokeAsync("UnsubscribeFromOrder", Guid.NewGuid().ToString());

        await connection.StopAsync();
    }
}
