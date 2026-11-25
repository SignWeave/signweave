[Documentation](../README.md) › Guides

# Subscribe to a hub

A SignalR hub gets a typed client: a method per hub method, and an `on…` method per event the hub sends. The events are the methods of the hub's receiver interface; a plain `Hub` that sends with `SendAsync` declares them with `[HubSendEvent]` ([What is read from a hub](../reference/hub-clients.md#what-is-read-from-a-hub)).

The backend of the TypeScript and .NET examples:

<!-- snippet: tests/SignWeave.Docs.Tests/Backend/Notebook.cs#hub -->
```csharp
public interface INotesReceiver
{
    Task NoteChanged(Note note);
}

[Authorize]
public sealed class NotesHub(NoteStore notes) : Hub<INotesReceiver>
{
    public Task<int> CountNotes() => Task.FromResult(notes.Count);
}
```

The Vue and React examples are from the sample frontends, whose hub reports the status of an order (`OrderTrackingHub`).

## TypeScript

`create<Hub>HubClient` wraps a SignalR connection that you build and start yourself:

<!-- snippet: tests/SignWeave.Docs.Tests/Examples/typescript/hub.ts#hub -->
```ts
import { HubConnectionBuilder } from "@microsoft/signalr";
import { createNotesHubClient } from "./generated/hub-client";
import type { Note } from "./generated/schema";

export async function watchNotes(baseUrl: string, token: () => string, onChange: (note: Note) => void) {
    const connection = new HubConnectionBuilder()
        .withUrl(`${baseUrl}/hubs/notes`, { accessTokenFactory: token })     // the bearer token, asked for when connecting
        .withAutomaticReconnect()
        .build();
    const hub = createNotesHubClient(connection);

    const unsubscribe = hub.onNoteChanged(onChange);     // a typed event; subscribe before the connection starts
    await connection.start();
    const count = await hub.countNotes();                // a typed hub method

    return {
        count,
        async stop(): Promise<void> {
            unsubscribe();
            await connection.stop();
        },
    };
}
```

- An `on…` method returns a function that ends the subscription.
- Reconnecting, the transport and the token are settings of the connection, so they are SignalR's: `withAutomaticReconnect()`, `accessTokenFactory`.
- `@microsoft/signalr` is a dependency of your project.

## Vue

`use<Hub>Hub` builds the connection, with SignalR's automatic reconnect, and stops it when the component's scope ends:

<!-- snippet: samples/frontends/vue/src/views/Order.vue#vue-hub -->
```ts
const { client: hubClient, state: hubState, start } = useOrderTrackingHub({
    url: "/hubs/order-tracking",
    autoConnect: false,
});
```

`client` is `null` until the connection is started, so the handlers are attached in a `watch` on it:

<!-- snippet: samples/frontends/vue/src/views/Order.vue#vue-hub-events -->
```ts
watch(hubClient, (c, _previous, onCleanup) => {
    if (!c) return;

    void c.subscribeToOrder(props.id);

    const unsubStatus = c.onOrderStatusChanged((orderId, newStatus) => {
        if (orderId !== props.id || !order.value) return;
        order.value = { ...order.value, status: newStatus };
        if (!isCancellable(newStatus)) {
            showCancelInput.value = false;
        }
    });

    const unsubDriver = c.onDriverLocationUpdated((orderId, location) => {
        if (orderId !== props.id) return;
        const ts = new Date().toLocaleTimeString();
        driverLocationText.value = `Driver is at ${location.lat.toFixed(4)}, ${location.lng.toFixed(4)}, updated ${ts}`;
    });

    const unsubCancelled = c.onOrderCancelled((orderId, reason) => {
        if (orderId !== props.id || !order.value) return;
        order.value = { ...order.value, status: "cancelled" };
        cancelReason.value = reason;
        showCancelInput.value = false;
    });

    onCleanup(() => {
        unsubStatus();
        unsubDriver();
        unsubCancelled();
    });
});
```

- The composable returns `{ state, error, client, start, stop }`. `state` is the connection's `HubConnectionState`, `Connecting` while it starts. After `stop()` the client is `null` again, which ends the `watch` above with its cleanup.
- With `autoConnect: false` the connection starts when you call `start()`; by default it starts at once.
- `accessTokenFactory` in the options is passed to SignalR ([sign in and send a bearer token](authentication.md)).

## React

`use<Hub>Hub` builds the connection in an effect and stops it when the component unmounts:

<!-- snippet: samples/frontends/react/src/pages/Order.tsx#react-hub -->
```tsx
const { state, error, client } = useOrderTrackingHub({
    url: "/hubs/order-tracking",
    autoConnect: true,
});
```

`client` is `null` until the connection is started:

<!-- snippet: samples/frontends/react/src/pages/Order.tsx#react-hub-events -->
```tsx
useEffect(() => {
    if (!client || !id || subscribedRef.current) return;
    subscribedRef.current = true;

    void client.subscribeToOrder(id);

    const unsub1 = client.onOrderStatusChanged((_orderId, newStatus) => {
        setOrder(prev => (prev ? { ...prev, status: newStatus } : prev));
    });

    const unsub2 = client.onDriverLocationUpdated((_orderId, location) => {
        setDriverLocation(location);
    });

    const unsub3 = client.onOrderCancelled((_orderId, _reason) => {
        setOrder(prev => (prev ? { ...prev, status: "cancelled" } : prev));
    });

    return () => {
        unsub1();
        unsub2();
        unsub3();
        subscribedRef.current = false;
    };
}, [client, id]);
```

- The hook returns `{ state, error, client, start, stop }`, as the Vue composable does, with the same meaning: `client` is `null` after `stop()`, a second `start()` while one runs is that start, and a stop during a start is no error. The connection is built again when `options.url` changes.
- With `autoConnect: false` the connection starts when you call `start()`, or once `autoConnect` becomes `true`, for example after the user signed in. After the token changed, `stop()` and `start()` connect with the new one.

## .NET

`client.Hubs.<Hub>` owns its connection and starts it with the first call of a hub method. Subscribe before that:

The .NET examples of this page are from one file with these `using` lines, next to the implicit usings of an SDK project. The types of the backend are in `Notebook.Client.Contracts`, the clients and result records in `Notebook.Client.Rest`:

<!-- snippet: tests/SignWeave.Docs.Tests/Examples/dotnet/AuthAndHubs.cs#auth-usings -->
```csharp
using Notebook.Client;
using Notebook.Client.Contracts;
using Notebook.Client.Options;
using Notebook.Client.Rest;
```

<!-- snippet: tests/SignWeave.Docs.Tests/Examples/dotnet/AuthAndHubs.cs#hub -->
```csharp
public static async Task<(int Count, IDisposable Subscription)> WatchNotesAsync(INotebookClient client, Action<Note> onChange)
{
    var hub = client.Hubs.Notes;

    var subscription = hub.OnNoteChanged(onChange);          // a typed event; this does not connect yet
    var count = await hub.CountNotesAsync();                 // a typed hub method; the first call connects
    return (count, subscription);                            // dispose the subscription to end it
}
```

The connection reconnects by itself (`AutoReconnect` in the options of the hub, on by default). The client reports what happens to the connection and lets you control it:

<!-- snippet: tests/SignWeave.Docs.Tests/Examples/dotnet/AuthAndHubs.cs#hub-lifecycle -->
```csharp
public static async Task<string> ReconnectAsync(INotebookClient client)
{
    var hub = client.Hubs.Notes;
    using var closed = hub.OnClosed(error =>
    {
        Console.WriteLine($"The connection closed: {error?.Message ?? "it was stopped"}");
        return Task.CompletedTask;
    });

    // A connection reads its token when it connects. After the token changed, connect again:
    await hub.RestartAsync();
    return $"{hub.State}, connection {hub.ConnectionId}";    // Connected
}
```

- `StartAsync`, `StopAsync` and `RestartAsync`; `State` and `ConnectionId`; `OnReconnecting`, `OnReconnected` and `OnClosed`.
- The connection lives as long as the façade. A page subscribes and disposes its subscriptions; it does not stop the connection.

## See also

- [Hub clients](../reference/hub-clients.md): what is read from a hub, and what is not yet (streams).
- The order page of each sample under [`samples/frontends`](../../samples/frontends/README.md).
