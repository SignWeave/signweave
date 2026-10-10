using System.Text.Json;
using System.Text.Json.Serialization;
using Microsoft.AspNetCore.Http.Connections;
using Microsoft.AspNetCore.SignalR.Client;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using SampleBackend.Common;
using SampleBackend.Orders;
using Xunit;

namespace SignWeave.Generators.DotNet.Tests.Integration;

/// <summary>
/// Runtime invocation test for a unary (request/response) hub method — issue #22.
/// The generated <c>GetSnapshotAsync(orderId)</c> must send exactly the argument count
/// the server expects. Only an over-the-wire call exposes an arity mismatch: the emitter's
/// substring tests and the in-process compile tests both pass while the client is uncallable.
/// Drives the REAL, freshly-generated <c>OrderTrackingHubClient</c> against a real
/// in-process <c>HubConnection</c>, exactly the reproduction the #3 harness worked around.
/// </summary>
public sealed class GeneratedHubInvocationTests
    : IClassFixture<SampleBackendFactory>, IClassFixture<GeneratedDotNetClientFixture>
{
    private static readonly Guid RestaurantId = Guid.Parse("11111111-1111-1111-1111-111111111111");
    private static readonly Guid PizzaId = Guid.Parse("11111111-1111-1111-1111-000000000001");
    private static readonly Address SomeAddress = new("Karl-Marx-Str. 1", null, "Berlin", "12043", "DE");

    private readonly SampleBackendFactory _factory;
    private readonly GeneratedDotNetClientFixture _generated;

    public GeneratedHubInvocationTests(SampleBackendFactory factory, GeneratedDotNetClientFixture generated)
    {
        _factory = factory;
        _generated = generated;
    }

    [Fact(Timeout = 30_000)]
    public async Task GetSnapshotAsync_InvokesUnaryHubMethod_AndReturnsSnapshot()
    {
        // Seed a real order the hub's GetSnapshot can resolve (the in-memory store is a singleton).
        Guid orderId;
        using (var scope = _factory.Services.CreateScope())
        {
            var store = scope.ServiceProvider.GetRequiredService<IOrderStore>();
            var placed = await store.PlaceAsync(
                new PlaceOrderRequest(RestaurantId, [new OrderItemDraft(PizzaId, 1)], SomeAddress, new CashPayment()),
                CancellationToken.None);
            orderId = placed.Id;
        }

        var server = _factory.Server;
        await using var connection = BuildConnection(server);
        await using var client = _generated.NewClient(connection);

        await client.StartAsync();

        // Before the #22 fix this throws InvalidDataException:
        // "Invocation provides 1 argument(s) but target expects 2." — the server counts the
        // stripped CancellationToken as a wire argument. After the fix the arity matches.
        var snapshot = await client.GetSnapshotAsync(orderId.ToString());

        Assert.NotNull(snapshot);
        Assert.Equal(orderId, (Guid)((dynamic)snapshot!).OrderId);
    }

    private static HubConnection BuildConnection(TestServer server)
        => new HubConnectionBuilder()
            .WithUrl(
                new Uri(server.BaseAddress, "hubs/order-tracking"),
                o =>
                {
                    o.HttpMessageHandlerFactory = _ => server.CreateHandler();
                    // Long polling keeps every request inside the test server. A WebSocket attempt
                    // bypasses the handler and reaches whatever listens on port 80 (#114).
                    o.Transports = HttpTransportType.LongPolling;
                })
            .AddJsonProtocol(o =>
            {
                o.PayloadSerializerOptions.PropertyNamingPolicy = JsonNamingPolicy.CamelCase;
                o.PayloadSerializerOptions.Converters.Add(new JsonStringEnumConverter(JsonNamingPolicy.CamelCase));
            })
            .Build();
}
