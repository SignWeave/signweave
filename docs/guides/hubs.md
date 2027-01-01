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

The entry point (`create<Backend>Client` in `client.ts`) has one connection per hub under `hubs`, which every part of the application shares. It is created when the hub is first used, and you start it:

<!-- snippet: tests/SignWeave.Docs.Tests/Examples/typescript/entry.ts#entry-hub -->
```ts
export async function watchNotesShared(client: NotebookClient, onChange: (note: Note) => void) {
    const hub = client.hubs.notes;                           // one connection, whoever asks for it
    const unsubscribe = hub.client.onNoteChanged(onChange);  // subscribe before or after the start
    await hub.start();                                       // a start while one runs is that start
    const count = await hub.client.countNotes();
    return { count, unsubscribe };
}
```

- `hub.client` is the typed client of the hub on that connection. `start()` and `stop()` are the connection's, for everyone who uses it: a start of a connection that is up does nothing, and a page that only subscribes ends its subscriptions, not the connection. `client.stop()` stops every hub connection of the entry point.
- `state`, `error` and `connectionId` say where the connection is; `onStateChanged(listener)` calls the listener on every change and returns the function that ends it.
- The URL is the path read from the backend's `MapHub` call behind `baseUrl`; `hubs: { notes: { path } }` or `{ url }` in the options replace it, as the .NET client's options do. `configure` or `configureHubs` change the connection's builder ([The TypeScript entry point](../reference/typescript-client.md)).
- The connection reconnects by itself (`autoReconnect`, on by default), with SignalR's four attempts, after waits of 0, 2, 10 and 30 seconds. If all of them fail, it closes: `state` is `Disconnected`, without an `error`, until you call `start()`. A first start that fails is not tried again either. For other waits set `autoReconnect: false` and call `withAutomaticReconnect([…])` in `configure`; the builder throws when it is called a second time.

The token of `accessTokenFactory` is asked for whenever the connection connects. After it changed, connect again:

<!-- snippet: tests/SignWeave.Docs.Tests/Examples/typescript/entry.ts#entry-restart -->
```ts
export async function afterSignIn(client: NotebookClient): Promise<string> {
    // A connection reads its token when it connects. After the token changed, connect again:
    await client.hubs.notes.restart();
    return client.hubs.notes.state;                          // "Connected"
}
```

Without the entry point, `create<Hub>HubClient` wraps a SignalR connection that you build and start yourself:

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
- `@microsoft/signalr` is a dependency of your project: `npm install @microsoft/signalr`.

## Vue

`use<Hub>Hub()` follows the shared connection of the entry point that the application provides ([getting started](../getting-started.md#vue)); it starts the connection, and leaves it running when the component's scope ends:

<!-- snippet: samples/frontends/vue/src/views/Order.vue#vue-hub -->
```ts
// The connection of the provided client, shared by every page; it stays when the page is left.
const { client: hubClient, state: hubState, start } = useOrderTrackingHub({ autoConnect: false });
```

On the shared connection `client` is there from the start, whether the connection is up or not. Register the handlers in `setup()`; a handler stays across reconnects and restarts, and every handler registered through the composable's client is removed when the component's scope ends. A call of a hub method needs the connection up, so it goes where `state` becomes `Connected`:

<!-- snippet: samples/frontends/vue/src/views/Order.vue#vue-hub-events -->
```ts
// The client of the shared connection is there from the start. A handler registered through it
// stays across reconnects and restarts, and is removed when the page is left.
hubClient.value.onOrderStatusChanged((orderId, newStatus) => {
    if (orderId !== props.id || !order.value) return;
    order.value = { ...order.value, status: newStatus };
    if (!isCancellable(newStatus)) {
        showCancelInput.value = false;
    }
});

hubClient.value.onDriverLocationUpdated((orderId, location) => {
    if (orderId !== props.id) return;
    const ts = new Date().toLocaleTimeString();
    driverLocationText.value = `Driver is at ${location.lat.toFixed(4)}, ${location.lng.toFixed(4)}, updated ${ts}`;
});

hubClient.value.onOrderCancelled((orderId, reason) => {
    if (orderId !== props.id || !order.value) return;
    order.value = { ...order.value, status: "cancelled" };
    cancelReason.value = reason;
    showCancelInput.value = false;
});

// A call needs the connection up: the page asks for its order's events whenever it connects.
// The connection may be up already when the page opens, hence immediate.
watch(hubState, (s) => {
    connectionState.value = s;
    if (s === HubConnectionState.Connected) void hubClient.value.subscribeToOrder(props.id);
}, { immediate: true });
```

- The composable returns `{ state, error, client, start, stop }`. `state` is the connection's `HubConnectionState`, `Connecting` while it starts; it is the only thing that tells whether the connection is up. On the shared connection `stop()` stops it for every component; a component that only leaves does not call it.
- With `autoConnect: false` the connection starts when you call `start()`; by default it starts at once.
- The token is the entry point's `accessTokenFactory`, asked for whenever the connection connects; after it changed, `useSampleBackendClient().hubs.orderTracking.restart()` connects with the new one ([sign in and send a bearer token](authentication.md)).
- `useOrderTrackingHub({ url, accessTokenFactory })` builds a connection of the composable's own instead, as before the entry point: with SignalR's automatic reconnect, stopped when the component's scope ends, without a provided client. Its `client` is `null` until the connection is up, so handlers go into a `watch` on it. A `url` and a token belong together: without a `url` neither `accessTokenFactory` is taken nor a `url` that may be `undefined`, so the mode cannot change unnoticed.

## React

`use<Hub>Hub()` follows the shared connection of the entry point that the provider holds ([getting started](../getting-started.md#react)); it starts the connection, and leaves it running when the component unmounts:

<!-- snippet: samples/frontends/react/src/pages/Order.tsx#react-hub -->
```tsx
// The connection of the provided client, shared by every page; it stays when the page unmounts.
const { state, error, client } = useOrderTrackingHub({ autoConnect: true });
```

On the shared connection `client` is there from the first render and keeps its identity. Register each handler in an effect and return the unsubscribe it gives as the effect's cleanup; a handler stays across reconnects and restarts, and whatever is still registered through the hook's client is removed when the component unmounts. A call of a hub method needs the connection up, so it depends on `state`:

<!-- snippet: samples/frontends/react/src/pages/Order.tsx#react-hub-events -->
```tsx
// The client of the shared connection is there from the first render and keeps its identity.
// Each handler is registered in an effect whose cleanup is the unsubscribe it returns; it
// stays across reconnects and restarts.
useEffect(() => {
    const unsubStatus = client.onOrderStatusChanged((_orderId, newStatus) => {
        setOrder(prev => (prev ? { ...prev, status: newStatus } : prev));
    });
    const unsubDriver = client.onDriverLocationUpdated((_orderId, location) => setDriverLocation(location));
    const unsubCancelled = client.onOrderCancelled(() => {
        setOrder(prev => (prev ? { ...prev, status: "cancelled" } : prev));
    });
    return () => {
        unsubStatus();
        unsubDriver();
        unsubCancelled();
    };
}, [client]);

// A call needs the connection up: the page asks for its order's events whenever it connects.
useEffect(() => {
    if (state === HubConnectionState.Connected && id) void client.subscribeToOrder(id);
}, [client, state, id]);
```

- The hook returns `{ state, error, client, start, stop }`, as the Vue composable does, with the same meaning: `state` tells whether the connection is up (from the first render, also on a connection that is up already), a second `start()` while one runs is that start, and a stop during a start is no error. On the shared connection `stop()` stops it for every component.
- With `autoConnect: false` the connection starts when you call `start()`, or once `autoConnect` becomes `true`, for example after the user signed in. After the token changed, `useSampleBackendClient().hubs.orderTracking.restart()` connects with the new one.
- `useOrderTrackingHub({ url, accessTokenFactory })` builds a connection of the hook's own instead, as before the entry point: stopped when the component unmounts, built again when `url` changes, without a provider.

## .NET

`client.Hubs.<Hub>` owns its connection and starts it with the first call of a hub method. Subscribe before that:

The .NET examples of this page are from one file with these `using` lines, next to the implicit usings of an SDK project. The types of the backend are in `Notebook.Client.Contracts`, the REST clients and result records in `Notebook.Client.Rest`. The hub clients are in `Notebook.Client.Hubs`, which you import where you name their type (`INotesHubClient`):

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

The connection reconnects by itself (`AutoReconnect` in the options of the hub, on by default). While it waits for its next attempt, a call of a hub method throws an `InvalidOperationException`; a call made during an attempt waits for the end of that attempt. After SignalR's four attempts, with waits of 0, 2, 10 and 30 seconds, it gives up and raises `OnClosed`; `StartAsync` or the next call of a hub method connects again. A page that only subscribes has to call `StartAsync` itself.

The client reports what happens to the connection and lets you control it:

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

### End the client within a time limit

Disposing the façade stops its connections. It also ends a start that is under way: the call that began it gets an `ObjectDisposedException`. The disposal has no time limit of its own, and it can take long when the server or the network no longer answers, or when your `AccessTokenProvider` was asked during an automatic reconnect and has not answered yet. An application that has to be done in time, such as a plugin that is unloaded or a desktop application that closes, waits no longer than a limit it chooses:

<!-- snippet: tests/SignWeave.Docs.Tests/Examples/dotnet/AuthAndHubs.cs#hub-shutdown -->
```csharp
/// <summary>Ends the client. False: the limit was over first, and the disposal goes on in the background.</summary>
public static async Task<bool> ShutDownAsync(
    IAsyncDisposable client,                                 // the façade
    CancellationTokenSource calls,                           // its token went to the application's own calls
    IEnumerable<IDisposable> subscriptions,
    TimeSpan limit)
{
    calls.Cancel();                                          // first those calls
    foreach (var subscription in subscriptions)              // and the subscriptions
        subscription.Dispose();

    var closing = client.DisposeAsync().AsTask();            // ends a start under way, stops the connections
    if (await Task.WhenAny(closing, Task.Delay(limit)).ConfigureAwait(false) == closing)
    {
        await closing.ConfigureAwait(false);                 // throws what the disposal threw
        return true;
    }

    // Nobody awaits it any more: observe its exception, or log it here.
    _ = closing.ContinueWith(late => late.Exception, TaskContinuationOptions.OnlyOnFaulted);
    return false;
}
```

- **From the moment the disposal begins, the client is refused to code that comes late:** a new REST call, and a first use of a hub, throws an `ObjectDisposedException` ([After the disposal](../reference/dotnet-client.md#after-the-disposal)).
- **After the limit the disposal goes on in the background.** Nothing cancels it. Until it is over, a connection can still be open, and the client can still use what its options gave it, such as your `AccessTokenProvider` or `HttpMessageHandler`.
- **The token of `StopAsync` is no limit.** SignalR does not look at it: `StopAsync(token)` finishes when the connection is stopped, even if the token expired long before.
- **A handler of an event that is still running is not waited for,** also when the disposal is done within the limit. If your application must not go on before it has ended, wait for it yourself.
- **On .NET 6 and later** `await closing.WaitAsync(limit)` is the same wait. It throws a `TimeoutException` where the example returns `false`, and the disposal goes on just the same.
- **Where you cannot `await`,** as in the `Dispose()` of a plugin, you can block on the example: `ShutDownAsync(…).GetAwaiter().GetResult()`. Neither the example nor the generated client needs the blocked thread. An `AccessTokenProvider` or an `HttpMessageHandler` of yours may need it: a start asks them on the thread that began the start, and after an `await` without `ConfigureAwait(false)` they go on there. While you block that thread, such a start does not end, and the example waits until the limit. So write `ConfigureAwait(false)` at their awaits.
- **With dependency injection** the container disposes the façade: pass the `ServiceProvider` as `client`.

## See also

- [Hub clients](../reference/hub-clients.md): what is read from a hub, and what is not yet (streams).
- The samples under [`samples/frontends`](https://github.com/SignWeave/signweave/blob/main/samples/frontends/README.md): the order page of `vanilla-ts`, `vue`, `react` and `blazor`, and the inbox of `auth-vue`, whose hub needs a bearer token.
