[Documentation](../README.md) › Reference

# Hub clients

A hub gets a typed client: one method per hub method, and one `on…` method per event: a method of the hub's receiver interface (`Hub<TClient>`, or `[HubReceiver(typeof(…))]` on a plain `Hub`), or an event a `[HubSendEvent]` on the hub declares.

**TypeScript.** The entry point (`create<Backend>Client`) has one shared connection per hub under `hubs`, with its typed client, `start`, `stop`, `restart` and its state ([The TypeScript entry point](typescript-client.md#hubs)). Underneath, `create<Hub>HubClient(connection)` wraps a SignalR `HubConnection`, and you can build and start one yourself. An `on…` method returns a function that ends the subscription.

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

**Vue and React.** `use<Hub>Hub(options)` without a `url` follows the shared connection of the provided entry point (the Vue plugin or `provide<Backend>Client`, the React provider): it shows its state and starts it, and leaves it running when the component's scope ends or the component unmounts. With a `url` it builds a connection of its own, with SignalR's automatic reconnect, and stops it when the component's scope ends.

| Option | Meaning |
|---|---|
| `url` | The hub's URL, as you would pass it to `withUrl`, for a connection of the wrapper's own. Without it, the shared connection; then a client has to be provided, or the wrapper throws. |
| `accessTokenFactory` | For a connection of the wrapper's own: passed to SignalR, which calls it when it connects. The shared connection asks the entry point's. |
| `autoConnect` | `false`: do not connect at once. Default `true`. |

- **Both** return `{ state, error, client, start, stop }`, with one meaning:
  - `state` is the connection's `HubConnectionState`: `Disconnected`, `Connecting` while `start()` runs, `Connected`, `Reconnecting`.
  - `client` of the shared connection is there from the start and keeps its identity: an `on…` handler registered through it at any time stays across reconnects and restarts, and every handler registered through it is removed when the component's scope ends or the component unmounts (the composable and the hook hand out a view of `hubs.<hub>.client` that keeps them, `trackedHubClient` of `client.ts`). `client` of a connection of the wrapper's own is set while the connection is up (also while it reconnects), and `null` before the first start, after `stop()` and after the connection closed; attach handlers where it becomes set, and detach them where it becomes `null`.
  - `start()` resolves when the connection is up, and also when the start failed: it does not reject, `state` is `Disconnected` then and `error` says why. (The `start()` of the entry point's `hubs.<hub>` rejects.) A `start()` while one is under way is that start (the same promise); a `start()` of a connection that is up or reconnects does nothing.
  - `stop()` stops the connection, also one that is starting; such a start then resolves without an `error`, since a stop the caller asked for is none. `error` holds what made the last start fail, or what closed the connection; a connection that closes because every automatic reconnect failed has none.
  - The connection asks for the token when it connects, so `stop()` and `start()` connect with a token that changed; on the shared connection the entry point's `restart()` does it in one.
  - On the shared connection `start()` and `stop()` are the connection's, for every component that uses it. Whether it is up is said by `state` only, from the first render on.
- **Vue**: `client`, `state` and `error` are refs. With `autoConnect: false` the connection starts when you call `start()`.
- **React**: with `autoConnect: false` the connection starts when you call `start()`, or when `autoConnect` becomes `true`. The connection of the hook's own asks the `accessTokenFactory` of the latest render, and a new `url` builds a new one.

From the Vue sample:

<!-- snippet: samples/frontends/vue/src/views/Order.vue#vue-hub -->
```ts
// The connection of the provided client, shared by every page; it stays when the page is left.
const { client: hubClient, state: hubState, start } = useOrderTrackingHub({ autoConnect: false });
```

**.NET.** `client.Hubs.<Hub>` connects by itself: the first call of a hub method starts the connection. Subscribe before that. An `On…` method returns an `IDisposable` that ends the subscription. The handler of an event is an `Action`, so an `async` lambda there is `async void`: nobody waits for it, and it has to catch its own exceptions.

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

- `StartAsync`, `StopAsync` and `RestartAsync` control the connection; `State` and `ConnectionId` describe it.
- A start that is under way ends when the token of the call that began it is cancelled (a `TaskCanceledException` with that token), or when the client is disposed (an `ObjectDisposedException`), also inside `RestartAsync` and in the first call of a hub method. A call of a hub method that is already on its way when the client is disposed ends with a `TaskCanceledException`. A disposed client refuses every start, also of a hub that was not used before ([After the disposal](dotnet-client.md#after-the-disposal)).
- `OnReconnecting`, `OnReconnected` and `OnClosed` report what happens to it. Their handlers return a `Task`.
- While the connection reconnects (`State` is `Reconnecting`), a call of a hub method throws an `InvalidOperationException` and is not sent later; only a call made during an attempt waits for the end of that attempt. `StartAsync` returns although the connection is not up. Call again after `OnReconnected`, or connect at once with `RestartAsync()`. When SignalR has given up (`OnClosed`), the next call starts the connection again.
- A connection reads its token when it connects. After the token changed, `RestartAsync()` connects again with the new one.
- Without the façade, `new <Hub>HubClient(connection)` wraps a `HubConnection` that you build. The first call of a hub method starts it, and disposing the client disposes the connection too. The options of the façade do not apply: the URL, the token, the automatic reconnect and the JSON settings are those of your `HubConnectionBuilder`. Where the hubs write enums as names, numbers as strings or property names that are not camelCase, set the same there with `AddJsonProtocol` ([Serialization: Hubs](serialization.md#hubs-addjsonprotocol)).

What the hub clients do not cover yet is listed under [Streams](#streams) and in [diagnostics.md](../diagnostics.md) (`SW3xxx`). What `[Authorize]` requires is in the doc comments, below.

## What is read from a hub

- **Which hubs:** (for controllers see [Which controllers](routes-and-url-values.md#which-controllers)) every hub class of the backend project, and every hub of a project it references that a `MapHub<T>(…)` call in the code that runs at startup maps (#254), with what that project declares for it: its receiver interface, its `[HubSendEvent]`s, its payload types. A hub of a referenced project that nothing maps is not a hub of the backend, and stays out. A mapped hub of a package or a DLL has no source to read: no client has it, and warning `SW3010` names it; not when the package maps it in a method of its own (`app.MapLibHubs()`), whose `MapHub` call is not in the source that is read.

- **The hub's methods:** the methods SignalR lets a client invoke: the public instance methods of the hub class and of its base classes up to `Hub`, generic and abstract ones too, an overridden method once. Not an override of a method of `object` (`ToString`) or of `Hub` (`OnConnectedAsync`), not the `Dispose()` with which a hub that names `IDisposable` itself implements it, and no static, protected or internal method. A result that may be `null` is typed with it (`Task<Message?>` is `Promise<Message | null>` and `Task<Message?>`); in code without nullable annotations that is every result of a reference type, as for a REST body. `[ClientExclude]` leaves a method out of the client only; SignalR still calls it. A method that hides one of a base hub with `new` is a second method of that name for SignalR: see `SW3004` below.
- **The events:** the methods of the receiver interface and of the interfaces it extends, `TClient` of `Hub<TClient>`, or the interface a `[HubReceiver(typeof(…))]` on the hub or a base hub names ([ADR 0008](../adr/0008-signalr-hub-tclient-required.md)). Next to them, or instead of them, each `[HubSendEvent("name", typeof(Payload), …)]` on the hub or a base hub is an event: the name the hub's `SendAsync` sends, with one parameter per type, in their order (none, one or several). The client's name is the event name with an upper-case first letter (`userJoined` is `onUserJoined`, `order-changed` is `onOrderChanged`); it subscribes under the event name. Such a parameter can be null only where its type is a nullable value type (`typeof(int?)`), since `typeof` cannot say so for a reference type. An event of a name the hub has already, or of a name that gives no client name, is not applied (`SW3005`): without the characters that are no letter, digit or `_`, the name has to begin with a letter or `_` (`2ndTick` and `--` do not).
- **A plain `Hub` that declares no events** (no `[HubReceiver]`, no `[HubSendEvent]`) gets a client without events, with warning `SW3006`. One that also has no method a client can invoke gets no client at all, and no warning says so (`signweave inspect --explain` lists it as left out): if events are sent through it, from the hub or through `IHubContext`, declare them. What a hub sends with `Clients.All.SendAsync("name", …)` is not read from its code. A hub that sends nothing says so with `[HubReceiver]` and an interface without methods.

<!-- illustration: backend source that SignWeave reads -->
```csharp
[HubSendEvent("MessageReceived", typeof(ChatMessage))]
[HubSendEvent("userJoined", typeof(string), typeof(int))]
public class ChatHub : Hub
{
    public async Task Send(ChatMessage message)
    {
        await Clients.All.SendAsync("MessageReceived", message);
        await Clients.All.SendAsync("userJoined", message.Author, 2);
    }
}
```
- **The route**, for the .NET façade and the TypeScript entry point: the path of the `MapHub<THub>(…)` call, with or without its options lambda, as a constant (a literal, a `const`, a constant concatenation, `nameof`), behind the constant prefixes of the route groups it is called on (`app.MapGroup("/rt").MapHub<THub>("/x")`, in one chain, through local variables, nested, from a helper of the backend that returns a group in one expression), behind the path of a branch (`app.Map("/branch", b => b.UseEndpoints(e => …))` serves the hub at `/branch/…` only), in `UseEndpoints(e => …)` and in a helper method that takes the endpoint builder, through the calls of the helper; also in a project the backend references. Only calls in the code that runs at startup count: the program, a class named `…Startup`, and the methods they call. A path gets a leading `/`. A hub mapped at several paths is served at each; the façade uses the first call in the source, with warning `SW3009`.
  - **A call whose path cannot be read** (a `static readonly` field, an interpolated string with a value that is no string constant, a route parameter such as `{tenant}`, a group that is a field, a local builder assigned twice, `MapWhen`) gives the hub no URL, and warning `SW3007` says why. The URL is not guessed: set `<Hub>Hub.Path` or `<Hub>Hub.Url` in the façade's options, or the façade throws when it builds the connection.
  - **The URL in the façade's options:** `<Hub>Hub.Path` replaces the path that was read, behind `BaseAddress`; `<Hub>Hub.Url` replaces both, for a hub on another host or behind a reverse proxy's prefix ([.NET client options](dotnet-client.md)). The TypeScript entry point has the same in `hubs.<hub>.path` and `hubs.<hub>.url`, resolved by the same rules ([The TypeScript entry point](typescript-client.md#hubs)); `create<Hub>HubClient` wraps a connection you build with the URL, and `use<Hub>Hub` with a `url` takes it as it is.
  - **No `MapHub` call at all:** the façade and the entry point assume `/hubs/{name}` (the hub's name without `Hub`, lower case), with warning `SW3008`.
  - **`UsePathBase("/base")`** is not added: the hub is served with and without the base, so the path without it reaches it.
  - The warnings `SW3007`, `SW3008` and `SW3009` are reported for every target; for the TypeScript family since its entry point resolves hub URLs (#88). A hub whose path could not be read is still in the entry point's `hubs`: its `start()` rejects with a `TypeError` that says to set `hubs.<hub>.path` or `.url`, and `error` holds it; with one of them set it connects.
- **The names on the wire:** a client invokes a hub method and subscribes to an event under the name SignalR knows it by: the name of its `[HubMethodName]`, else the C# name with an `Async` suffix it may have (SignalR strips nothing). SignalR reads the attribute on a hub method and on a method of the receiver interface alike, and inherited: an override without one is called by the name of the method it overrides. The client method keeps the C# name (or its `[ClientRename]`), with the target's casing and the `Async` suffix of .NET.
- **Two hub methods of one name**, by overloading, by hiding a method of a base hub with `new`, or by a `[HubMethodName]` another method has (the case does not count), make SignalR refuse the hub when it is mapped, so the application does not start. None of them is in the client, and warning `SW3004` names them.
- **A generic hub method and a parameter passed by reference** (`out`, `ref`, `in`, `ref readonly`) make SignalR refuse the hub when it is mapped as well (#253): such a method is not in the client, and warning `SW3004` names it.
- **An event no client can subscribe to as declared** is not in the client either, with `SW3004` (#258): a generic event (`Task Notify<T>(T value)`), which SignalR sends with whatever type it is called with, and an event with a parameter passed by reference, for which SignalR's typed client of a `Hub<T>` throws at the first use of `Clients`, so the hub then sends none of its interface's events.
- **Parameter names** are the C# names. Where one cannot be written as it is, the client changes only its own side, since SignalR passes arguments by position: in .NET a keyword gets its `@` (`@event`), and the method's cancellation token is called `__ct` where a parameter is called `ct`; in TypeScript a reserved word (`delete`, `class`, `arguments`) and a name the generated client uses itself (`connection`, and `handler` in an event) get a trailing underscore (`delete_`).
- **A method or event whose name the client already uses gets a trailing underscore** (#270, #287). Its doc comment says why, so searching for the plain name finds it. SignalR still calls it by its own name.
  - TypeScript: a method `Then` becomes `then_`, because a `then` method would make the client "thenable" and `await` would call it. A method `OnGot` next to an event `Got` becomes `onGot_`, because `onGot` subscribes to the event.
  - .NET: methods `Start`, `Stop`, `Restart` and `Dispose` become `StartAsync_` and so on, because the client has its own `StartAsync`. Events `Closed`, `Reconnecting` and `Reconnected` become `OnClosed_` and so on.
  - If the new name is taken too, more underscores are added. The member that already had the name keeps it.
- **Authorization** ([ADR 0018, addendum](../adr/0018-authorization-derived-response-arms.md)): `[Authorize]` on the hub or a base hub, else the app's fallback policy, is what **connecting** requires. The server refuses a caller who fails it before a connection exists: the negotiation is answered 401, or 403 for an authenticated user who fails a role or a policy. `[Authorize]` on a method is what **a call** requires besides; SignalR checks it per call, and refuses a caller who fails it with an error for that call ("Failed to invoke 'Admin' because user is unauthorized") while the connection stays open. `[AllowAnonymous]` on a method skips that check, but does not let an anonymous caller connect to an authorized hub. The generated hub client says both in its doc comments, with the roles and the policy names; a policy's content is not read. There is no result type for a refused call: it throws, as every failed SignalR call does.
  - **TypeScript, Vue, React:** a refused start rejects with SignalR's `FailedToNegotiateWithServerError`, as a network error does; `refusedStatus(error)` of `hub-client.ts` tells them apart (401, 403, or `undefined`). The `start()` of the Vue composable and of the React hook does not reject: they keep the error in `error`.
  - **.NET:** `StartAsync`, or the first call, throws an `HttpRequestException` whose `StatusCode` is 401 or 403; for a network error it is null. A refused call throws a `HubException`.
  - **Not read:** `MapHub<T>(…).RequireAuthorization(…)`, and a policy built where the detector does not look (ADR 0032).
- **A service** that SignalR takes from the container is no parameter of the client method (#252): a parameter with `[FromServices]` or `[FromKeyedServices]`, and one whose type the startup code registers ([read as for an action](routes-and-url-values.md#what-is-a-parameter-of-the-client-method)), unless `HubOptions.DisableImplicitFromServicesParameters` is set for the hub: `AddHubOptions<THub>(o => …)` sets it for one hub and wins over `AddSignalR(o => …)` and `Configure<HubOptions>`, which set it for all. SignalR asks the container only, so a type that is not found registered, an interface too, stays a parameter (the caller can pass `null`). Where that reading is in doubt the parameter stays, with warning `SW2052`. With the switch set, `[FromKeyedServices]` makes `MapHub` throw.
- **A `CancellationToken` parameter** of a hub method that returns no stream makes the method uncallable; it is warning `SW3001`.
- **Payload types** have the hubs' JSON settings (`AddJsonProtocol`), not the controllers'. A type both use has the controllers' form; a hub method or event that reaches such a type the hubs write otherwise is left out, with `SW3022` ([Serialization: Hubs](serialization.md#hubs-addjsonprotocol)). The .NET façade builds its hub connections with the hubs' settings.

## Streams

- **A REST action that returns `IAsyncEnumerable<T>`** sends a JSON array, and the client reads it whole: `T[]` in TypeScript, `IEnumerable<T>` in .NET.
- **A hub method that returns a stream** (`IAsyncEnumerable<T>`, `ChannelReader<T>`) is left out of the generated hub clients, with warning `SW3002`; they cannot call one yet. The hub's other methods are generated. Call it on a SignalR connection, as below. The plain TypeScript and .NET hub clients are built around a connection you already have, and the TypeScript entry point hands out the shared one as `hubs.<hub>.connection`; the Vue composable with a `url` of its own, the React hook with one and the .NET façade keep theirs to themselves, so with those it takes a connection of your own.
- **A result or an event's argument that contains a stream** (`record Feed(IAsyncEnumerable<int> Items)`, `IAsyncEnumerable<int>[]`, an event `Tick(IAsyncEnumerable<int> items)`) cannot be sent by a hub: the JSON hub protocol serializes synchronously, the hub throws and closes the connection. Such a method or event is left out, with warning `SW3021`. In a hub method's parameter such a member is a list, which the hub reads; a controller writes it as an array too.
- **A hub method that takes a stream** is generated, with that parameter untyped (`unknown`, `object`) and warning `SW3003`. Pass the SignalR client's stream object: a `signalR.Subject` in TypeScript, an `IAsyncEnumerable<T>` or a `ChannelReader<T>` in .NET.
- **The type of a stream's items is not generated for the stream's sake.** No generated signature names it, so it is in the client only when something else there uses it. For the raw call, type the item yourself, or put `[ClientInclude]` on the item type in the backend (or name it with its full name in the target's `include` list): then it is generated and you can write `connection.stream<Item>(…)` / `StreamAsync<Item>(…)` with it. An `include` list leaves out everything it does not match, so a target that has no such list yet needs `"**"` next to the name.

<!-- illustration: SignalR's own API, on a connection of yours -->
```ts
connection.stream<number>("Counter", 3).subscribe({ next: n => console.log(n), complete() {}, error: console.error });
```

<!-- illustration: SignalR's own API, on a connection of yours -->
```csharp
await foreach (var n in connection.StreamAsync<int>("Counter", 3)) Console.WriteLine(n);
```
