using SignWeave.Tests.Backends;
using SignWeave.Tests.Shared;

namespace SignWeave.Generators.TypeScript.Tests.Integration;

/// <summary>
/// #62: a hub payload is typed with the hubs' JSON options (<c>AddJsonProtocol</c>), not with the
/// controllers'. What a hosted hub writes and reads is pinned by <c>SignalRJsonPremiseTests</c> in
/// the .NET generator's tests; here the generated client reads and sends it, and the script is
/// type-checked against the generated types before it runs.
/// </summary>
public sealed class HubJsonRoundTripTests
{
    private static string Schema(string backend)
        => RecordedRequests.Generate(InlineBackend.Compile(backend)).Single(f => f.RelativePath == "schema.ts").Contents.Replace("\r\n", "\n", StringComparison.Ordinal);

    [Fact]
    public void A_Hub_Payload_Has_The_Hubs_Names_And_A_Controller_Payload_The_Controllers()
    {
        var schema = Schema(HubBackends.HubJson);

        Assert.Contains("export interface OrderStatus {\n    order_id: string;\n    state: OrderState;\n    note?: string | null;\n}", schema, StringComparison.Ordinal);
        Assert.Contains("export type OrderState = \"Placed\" | \"Shipped\";", schema, StringComparison.Ordinal);
        Assert.Contains("export interface Ticket {\n    ticketId: string;\n    priority: Priority;\n}", schema, StringComparison.Ordinal);
        Assert.Contains("export const Priority = {", schema, StringComparison.Ordinal);
    }

    [Fact]
    public void A_Backend_With_Hubs_Only_Has_The_Hub_Protocols_CamelCase()
    {
        var schema = Schema(HubBackends.HubsOnlyJson);

        Assert.Contains("export interface OrderStatus {\n    orderId: string;\n    state: OrderState;\n    note: string | null;\n}", schema, StringComparison.Ordinal);
    }

    [TypeScriptFact]
    public async Task The_Client_Reads_And_Sends_What_The_Hub_Writes_And_Reads()
    {
        var lines = await HubRoundTrip.RunAsync(
            HubBackends.HubJson,
            """
            import { createOrdersHubClient } from "./hub-client";
            import type { OrderStatus } from "./schema";
            """,
            """
            const connection = connect("/hubs/orders");
            const hub = createOrdersHubClient(connection);
            const changed = new Promise<OrderStatus>(resolve => hub.onStatusChanged(resolve));
            await connection.start();
            await hub.subscribe();
            const status = await changed;
            print(status.order_id, status.state, status.state === "Shipped", "note" in status);
            const echoed = await hub.echo({ order_id: "o-2", state: "Placed", note: "n" });
            print(echoed.order_id, echoed.state, echoed.note ?? "none");
            """);

        Assert.Equal(["o-1 Shipped true false", "o-2 Placed n"], lines);
    }

    [TypeScriptFact]
    public async Task A_Client_Of_A_Backend_With_Hubs_Only_Reads_And_Sends_Its_Payloads()
    {
        var lines = await HubRoundTrip.RunAsync(
            HubBackends.HubsOnlyJson,
            """
            import { createOrdersHubClient } from "./hub-client";
            import { OrderState, type OrderStatus } from "./schema";
            """,
            """
            const connection = connect("/hubs/orders");
            const hub = createOrdersHubClient(connection);
            const changed = new Promise<OrderStatus>(resolve => hub.onStatusChanged(resolve));
            await connection.start();
            await hub.subscribe();
            const status = await changed;
            print(status.orderId, status.state === OrderState.Shipped, status.note);
            const echoed = await hub.echo({ orderId: "o-2", state: OrderState.Placed, note: null });
            print(echoed.orderId, echoed.state);
            """);

        Assert.Equal(["o-1 true null", "o-2 0"], lines);
    }
}
