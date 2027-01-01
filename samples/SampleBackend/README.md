# SampleBackend

A minimal ASP.NET Core host (`net10.0`) that demonstrates the kind of REST + SignalR
backend SignWeave is designed to generate clients for. It models a customer-
facing food-delivery flow: browse restaurants, place an order, then watch
its lifecycle live.

## Running

```bash
dotnet run --project samples/SampleBackend
```

The server listens on `http://localhost:5080` (pinned in `Properties/launchSettings.json`;
the sample frontends expect that port). Two restaurants are seeded with stable GUIDs at startup.

## REST quickstart

```bash
# List restaurants
curl http://localhost:5080/restaurants

# Mama Lina's full menu
curl http://localhost:5080/restaurants/11111111-1111-1111-1111-111111111111

# Place an order (1× Pizza Margherita, paid in cash)
curl -X POST http://localhost:5080/orders \
  -H "Content-Type: application/json" \
  -d '{
    "restaurantId":"11111111-1111-1111-1111-111111111111",
    "items":[{"menuItemId":"11111111-1111-1111-1111-000000000001","quantity":1}],
    "deliveryAddress":{
      "line1":"Karl-Marx-Str. 1","line2":null,
      "city":"Berlin","postalCode":"12043","country":"DE"
    },
    "payment":{"type":"cash"}
  }'
```

## SignalR live updates

The hub is mapped at `/hubs/order-tracking`. Subscribe to an order to receive
`OrderStatusChanged` events as the simulated lifecycle progresses
(`Placed → Accepted → Preparing → OutForDelivery → Delivered`), plus
`DriverLocationUpdated` pings while the driver is en route. A step takes 4 seconds; the setting
`OrderLifecycle:StepDelay` (environment variable `OrderLifecycle__StepDelay`, e.g. `00:01:00`) changes that.
The last step, from `OutForDelivery` to `Delivered`, does not follow the setting: it takes 6 seconds,
three driver pings 2 seconds apart. Cancelling an order (`POST /orders/{id}/cancel`) sends
`OrderCancelled` with the reason, and no `OrderStatusChanged`.

```typescript
import { HubConnectionBuilder } from "@microsoft/signalr";

const connection = new HubConnectionBuilder()
    .withUrl("http://localhost:5080/hubs/order-tracking")
    .build();

connection.on("OrderStatusChanged", (orderId, newStatus, at) => {
    console.log(orderId, newStatus, at);
});

await connection.start();
await connection.invoke("SubscribeToOrder", "<order-id-from-POST-/orders>");
```

## Server-sent events

`GET /orders/{id}/events` streams the order's status as server-sent events: the
current status first, then each change, until the order is delivered or cancelled.
The generated clients cannot read a stream (warning `SW2019`, accepted in
`signweave.warnings-baseline`). They give its URL instead (`events.url(id)` in TypeScript,
Vue and React, `EventsUrl(id)` in .NET), and the Vue sample opens an `EventSource` on it.

```bash
curl -N http://localhost:5080/orders/<order-id>/events
```

## What this sample is for

This is the reference input for SignWeave's tests and the backend of the sample
frontends in [`../frontends`](../frontends/README.md): the TypeScript, Vue, React and .NET
clients are generated from it, and the whole generated output is kept as snapshots under
`tests/*/Snapshots/SampleBackend`. Besides the delivery flow it has controllers that exist
mainly for the tests: `Files` (uploads and downloads; the Vue and Blazor samples link to its
report), `Items` (error bodies) and `Ping` (routes and enum wire formats).

The snippet above uses a plain SignalR connection to show what is on the wire. A generated
client replaces the strings with typed methods; see the sample frontends.
