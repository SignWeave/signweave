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
        await using var connection = _factory.CreateHubConnection();

        await connection.StartAsync();
        await connection.InvokeAsync("SubscribeToOrder", Guid.NewGuid().ToString());
        await connection.InvokeAsync("UnsubscribeFromOrder", Guid.NewGuid().ToString());

        await connection.StopAsync();
    }
}
