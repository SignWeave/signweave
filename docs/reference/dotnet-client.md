[Documentation](../README.md) › Reference

# The .NET client

The `dotnet` adapter generates a class library. `<Name>Client` is its way in (ADR 0012); `<Name>` is the backend project's name without its dots and the other characters a C# identifier cannot have, or the `clientName` target option. A project `My.Shop` gives `MyShopClient` and `AddMyShopClient`, in the namespace `My.Shop.Client`, which keeps the dot. Where `<Name>Client` or `I<Name>Client` is already the name of a controller's or a hub's client, or of its interface, `Api` is added to `<Name>` until it is not. For example, a `ShopController` in a project `Shop` has the client `ShopClient`, so the façade becomes `ShopApiClient`, with `ShopApiClientOptions` and `AddShopApiClient`. The same happens for an `IShopController` (client `IShopClient`), for a project `IShop` with a `ShopController`, and for a hub `ChatHub` in a project `ChatHub`. The controller's client keeps its name `ShopClient`. Names are compared with their case, as C# compares them. The TypeScript entry point has a similar rule (`createShopApiClient`), but it ignores case, so the two roots can differ.

Two controllers can clash as well: the client of an `IShopController` would be `IShopClient`, the interface of `ShopController`'s client. So `Api` is added to the name with the `I`: `IShopApiClient`, reached as `client.Rest.IShopApi`, with results such as `IShopApiListResult` (#318). The same holds for two hubs `ChatHub` and `IChatHub`. To choose the name yourself, put `[ClientRename]` on the controller or the hub.

A controller and a hub can also have clients of the same name: a `ChatHubController` and a hub `ChatHub` both give `ChatHubClient`, one in `Rest` and one in `Hubs` (and an `IChatHubController` gives `IChatHubClient`, the name of the hub client's interface). The façade's file writes these two with their namespace, so it compiles. Your own code that imports both `Rest` and `Hubs` must do the same, or use an alias, where it names `ChatHubClient`. The same is true for a type of the contracts named like the façade (a DTO `ShopApiClient`), when your code imports the root namespace and `Contracts` together.

In the examples the backend project is called `Notebook`.

<!-- snippet: tests/SignWeave.Docs.Tests/Examples/dotnet/Setup.cs#setup-usings -->
```csharp
using Microsoft.Extensions.DependencyInjection;
using Notebook.Client;
using Notebook.Client.Extensions;
using Notebook.Client.Options;
using Notebook.Client.Rest;
```

<!-- snippet: tests/SignWeave.Docs.Tests/Examples/dotnet/Setup.cs#register-client -->
```csharp
public static IServiceCollection AddNotebook(IServiceCollection services, Uri backend)
    => services.AddNotebookClient(options =>
    {
        options.BaseAddress = backend;                     // e.g. new Uri("https://api.example.com/")
    });
```

`Add<Name>Client` registers the façade as a singleton, as `<Name>Client` and as `I<Name>Client`. Without dependency injection, create it with its options and dispose it:

<!-- snippet: tests/SignWeave.Docs.Tests/Examples/dotnet/Setup.cs#create-client -->
```csharp
public static NotebookClient CreateClient(Uri backend)
    => new(new NotebookClientOptions { BaseAddress = backend });   // dispose it when you are done
```

Then call the backend through it:

<!-- snippet: tests/SignWeave.Docs.Tests/Examples/dotnet/Setup.cs#first-call -->
```csharp
public static async Task<string> ShowStatusAsync(INotebookClient client)
{
    try
    {
        var status = await client.Rest.Status.GetAsync().EnsureSuccess();   // ServiceStatus
        return $"Version {status.Version}, {status.Notes} notes";
    }
    catch (ApiException e)                                          // an HttpRequestException
    {
        return $"The backend answered {e.Status}";                  // not the success of the call
    }
}
```

## Namespaces

`<Root>` is the root namespace: `<Backend>.Client`, or the `rootNamespace` target option. Where the project's name is no C# namespace, `<Backend>` has a `_` for what does not fit: `my_shop.Client` for a project `my-shop`. A file that uses the client needs a `using` for each namespace it takes a type from.

| Namespace | What is in it |
|---|---|
| `<Root>` | The façade `<Name>Client` and `I<Name>Client`; `ApiResult`, the base of every result with its [status, headers and problem](responses.md#what-every-result-has), `ApiException`, `ApiProblem`, and `EnsureSuccess()` on a task (`ApiResultExtensions`); `FileResponse` and `FileUpload`. |
| `<Root>.Contracts` | The types of the backend, as records and enums. |
| `<Root>.Rest` | The REST clients and their interfaces, the result records (`<Controller><Action>Result`) and the form records (`<Controller><Action>Form`). |
| `<Root>.Hubs` | The hub clients and their interfaces. |
| `<Root>.Options` | `<Name>ClientOptions`. |
| `<Root>.Extensions` | `Add<Name>Client`. |

**Two clients in one file.** Each generated client has its own `ApiException`, in its root namespace. A file that imports the root namespaces of two clients cannot use the bare name `ApiException`: it is ambiguous there (CS0104). Name it by an alias (`using ShopError = Shop.Client.ApiException;`) or by its full name (`Shop.Client.ApiException`). `catch (HttpRequestException)` catches the exceptions of both clients ([`ApiException`](responses.md#apiexception)).

**Names that are C# keywords.** A backend can call a type, a member, an enum member, a type parameter, a parameter or a controller `@class`, `@default` or `@event`. The client declares and uses such a name with its `@`, so it is the same identifier (`Status.@default`, `client.@event`), and the name on the wire is the one without the `@`. A name that is put together from one needs none: `eventClient`, `classResult`. A type named `file`, `required`, `scoped` or `record`, which C# refuses or warns about as a type's name, gets its `@` as well.

**Generic types.** A type argument keeps its `null`: `Page<int?>` of the backend is `Page<int?>`. A member `T? From` of a type with `where T : struct` is a `Nullable<T>`, so the record has the constraint as well. Without the constraint `T?` is `T` itself for a value type, on the server and in the client: `Range<DateOnly>.From` is a `DateOnly`, which is never null and always sent (#477). Only a struct of the backend is different: it is a record class in the client, so its `T?` can be null there, which the server refuses. The constraint is left out in two cases:

- **The type has no `T?`,** itself or in a generic type it passes `T` on to. Then nothing depends on it.
- **A type argument somewhere is no value type in the client:** a struct of the backend (`Window<Money>`), which is a record class there, or a type that becomes `object` (`Window<DayOfWeek>`, `SW4002`). The constraint would refuse it. So that the `null` is kept for the other type arguments, they are nullable there: `Window<DateOnly>` is `Window<DateOnly?>`, whose members of the type `T` are nullable too. Not where `T` is the key of a dictionary, which System.Text.Json reads for no nullable type: there the other arguments stay as they are, and a response whose `T?` is null cannot be read (a `JsonException`).

## Method names

A method of a REST client or of a hub client has the name of its action or hub method with the suffix `Async`, once: `Get` is `GetAsync`, and an action that is called `GetAsync` already is `GetAsync` too, not `GetAsyncAsync`.

- **Two actions of one controller that differ only in the suffix** (`Get` and `GetAsync`) would be one method. Generation fails with the name-collision error; give one of them another name with `[ClientRename]`, which can be scoped to this target (`Targets = new[] { "dotnet" }`).
- **The types named after an action keep its name:** the result record of `FindAsync` is `<Controller>FindAsyncResult`.
- **A name the generated client uses itself gets a trailing underscore on your member** (#287). The client's own member keeps its name. Its doc comment says why, so searching for the plain name finds it.
  - A hub method `Start`, `Stop`, `Restart` or `Dispose` becomes `StartAsync_` and so on, because the hub client has `StartAsync` itself.
  - An event `Closed`, `Reconnecting` or `Reconnected` becomes `OnClosed_` and so on.
  - Two of your members that want one name: the first keeps it, the next gets `_` (`Start()` and `StartAsync()` give `StartAsync_` and `StartAsync__`).
  - A controller or hub named `ToString`, `Equals`, `GetHashCode` or `GetType`, or a hub named `DisposeAsync`, is `ToString_` and so on in `Rest` and `Hubs`.
  - SignalR still invokes and sends under the hub's own names.
- **A status with several bodies** that the client tells apart has one member per body in its case, named after the body's type (`NotFound(ProblemDetails? ProblemDetails, ErrorInfo? ErrorInfo)`); bodies it cannot tell apart are one `JsonElement? Value`, to read with the façade's JSON options ([An arm with several bodies](responses.md#an-arm-with-several-bodies)). Three cases have another type: the framework's `ProblemDetails` next to a validation problem is one `ProblemDetails? Value` ([A plain problem or a validation problem](responses.md#a-plain-problem-or-a-validation-problem)), a typed body next to one nobody declares is one `object? Value`, and bodies with a file among them are one `FileResponse Value`.
- **A hub is invoked under the method's own name,** whatever the client method is called.

## The URL of an operation

Every operation also has a method that gives its URL and sends nothing: `ExportAsync(…)` has `ExportUrl(…)`.

<!-- illustration: calls of a generated .NET client -->
```csharp
var file = await client.Rest.Documents.ExportAsync(id, new ExportQuery("pdf"));   // the call
Uri url = client.Rest.Documents.ExportUrl(id, new ExportQuery("pdf"));            // its URL only
```

Use it for a download link, an image `src`, or a request of your own.

- **The name** is the method's name without `Async`, plus `Url`. It cannot collide with a REST method, since those always end in `Async`.
- **The parameters** are the route values and the query parameters, in the order the `…Async` method has them. No body, no form, no header parameters, no `CancellationToken`.
- **The same rules as the call.** Both methods use one generated method per operation that builds the path and the query. So the values are encoded the same way, and the `…Url` method throws the same exception for what the call refuses: an empty path value, or an empty collection the server needs.
- **Absolute or relative:**
  - Absolute where the client knows its base address: the façade's `BaseAddress`, or else the `BaseAddress` of the `HttpClient`. It is combined with the path as `HttpClient` combines it when it sends, so a base address with a path keeps its path only if it ends with `/` (`https://host/api/`).
  - Relative (`UriKind.Relative`) for a client on an `HttpClient` without a `BaseAddress`. It has no leading `/` (`api/things/q?page=2`). A browser resolves such an `href` against the page's directory, not the site root. To anchor it, combine it yourself: `new Uri(baseUri, client.Rest.Things.FindUrl(2))`.
  - Never with a user name or a password. This is where it differs from the request: if the base address carries them, `request.RequestUri` keeps them, but `HttpClient` sends nothing of them in the URL, and the `…Url` result leaves them out.
- **Use `AbsoluteUri` (or `OriginalString` for a relative one)** to get the URL as text. `Uri.ToString()` shows some escaped characters unescaped.
- **Streaming operations** (warning `SW2019`) have the `…Url` method only, and no `…Async` method: the client cannot read a stream. Read it with `HttpClient` and `SseParser` on that URL ([Streams](responses.md#streams)). A controller whose actions all stream has a client with `…Url` methods only.

The Blazor sample links to its report like this:

<!-- snippet: samples/frontends/blazor/Pages/Index.razor#blazor-download-link -->
```csharp
// The URL of the report, for a plain link: the browser downloads it, and nothing is sent before.
// It is absolute, on the client's BaseAddress; AbsoluteUri keeps the URL as it is sent.
private string _reportUrl => Client.Rest.Files.ReportUrl().AbsoluteUri;
```

**A fake of a client interface** (`I<Controller>Client`) that you wrote by hand has to implement the `…Url` methods too. To keep a fake small, derive it from a class that throws `NotImplementedException` for them, or build the URL from the real client on a stub `HttpClient`.

## The façade and its options

- **`client.Rest.<Controller>`** is the REST client of one controller, **`client.Hubs.<Hub>`** the client of one hub. Both are created on first use.
- The façade owns one `HttpClient`, created when the REST clients are first used, and one connection per hub. Disposing it stops the connections and ends a start that is under way: the call that began it gets an `ObjectDisposedException` (#410). To wait for that no longer than your application can, see [End the client within a time limit](../guides/hubs.md#end-the-client-within-a-time-limit). An `HttpClient` of the options is yours: the façade neither changes nor disposes it. What a disposed client refuses is under [After the disposal](#after-the-disposal).

| Option (`<Name>ClientOptions`) | What it does |
|---|---|
| `BaseAddress` | The backend's address, for REST and the hubs. Required, unless the `HttpClient` of the options has one; both set and different is an `ArgumentException` that names both. Write it with a trailing `/` when it has a path (`https://example.com/api/`): REST paths are appended as relative URLs. |
| `AccessTokenProvider` | `Func<CancellationToken, Task<string?>>`: the bearer token, or `null` for none. It is asked for every REST request that has no `Authorization` header yet, and is set on that request, also one sent with an `HttpClient` of yours, where it wins over a default `Authorization` header of that client (a token of `null` leaves that header in place); a hub connection asks for it when it connects. The cancellation token it gets is the one of the REST call, or of the start of the hub connection, which the caller's token and the disposal of the client end: pass it on to what you await, or the disposal waits for it. During an automatic reconnect there is no such start. The token is then never cancelled, and the disposal waits until the provider has answered. |
| `ConfigureJson` | Changes the `JsonSerializerOptions` of the REST clients. They start with the property naming policy, the enum format and, where the backend writes numbers as strings or `NaN` and the infinities by name, the number handling SignWeave read from the backend. |
| `ConfigureHttpClient` | Changes the `HttpClient` the façade creates, when it is created: a timeout, default headers such as an API key. Not called for an `HttpClient` of the options. |
| `HttpMessageHandler` | `Func<HttpMessageHandler>`: the handler the requests go through, in place of an `HttpClientHandler`: a primary handler (a test server's, one with a proxy or client certificates, a `SocketsHttpHandler`), the first of a chain of `DelegatingHandler`s, or one of `IHttpClientFactory`. The façade calls it when the REST clients are first used; each hub connection calls it whenever it connects, for the negotiation and the HTTP transports (long polling, server-sent events), not for WebSockets (#89). Return a new handler on every call: the façade disposes its own when it is disposed, a hub connection its own when it stops; a handler returned again while it is in use throws an `InvalidOperationException`. |
| `DisposeHttpMessageHandlers` | `true` by default. `false` shares one handler, such as the one `IHttpClientFactory` hands out for a while: it may be returned on every call, and none is disposed. |
| `HttpClient` | An `HttpClient` of yours that the REST clients send with, also one that has sent requests already; the hubs do not use it. Its handlers and default headers apply; the façade neither changes nor disposes it. Without a base address of its own the requests get absolute URLs from `BaseAddress`; its base address serves the hubs as well where the options have none (#89). |
| `ConfigureAllHubs` | Changes the `IHubConnectionBuilder` of every hub. |
| `<Hub>Hub.Path` | The hub's path behind `BaseAddress`, in place of the path read from the backend's `MapHub` call. With or without a leading `/`. What is no path behind the base address throws an `ArgumentException` that points to `Url` when the hub's connection is built (#255): an absolute URL (`scheme://…`), a URL without its scheme (`//host/hub`), an empty `Path`. A `:` elsewhere is part of the path (`/hubs/a:b`). |
| `<Hub>Hub.Url` | The hub's URL, in place of `BaseAddress` and the path: for a hub on another host or behind a prefix of its own. A relative URL is resolved against `BaseAddress` as a link is (RFC 3986): against `https://host/app/`, `hubs/chat` is `https://host/app/hubs/chat`, but against `https://host/app` (no trailing slash) it is `https://host/hubs/chat`, and `/hubs/chat` is that against either. For a hub behind the base address, `Path` is the safer option: it always goes behind the whole base address. |
| `<Hub>Hub.AutoReconnect` | `true` by default: that hub's connection uses SignalR's `WithAutomaticReconnect()`. |
| `<Hub>Hub.Configure` | Changes the `IHubConnectionBuilder` of that hub. It runs before `ConfigureAllHubs`. |

- **Cookies and API keys** have no option of their own. Set an API key as a header in `ConfigureHttpClient` and in a hub's `Configure`. For a session cookie, share one `CookieContainer` between the handlers of `HttpMessageHandler` and the connection options of the hubs ([The hubs under the rule](../guides/authentication.md#the-hubs-under-the-rule)).
- **A handler of your own, or one of `IHttpClientFactory`,** is the option `HttpMessageHandler`. With dependency injection, the handler of a named client of the factory is set through the options; the façade is a singleton, so it keeps the REST clients' handler for its lifetime, and the factory's rotation of handlers reaches only the hub connections, which ask whenever they connect. For a façade that lives as long as the application, give the named client a primary handler that renews its connections (`SocketsHttpHandler` with `PooledConnectionLifetime`, on .NET 8 and later) and `SetHandlerLifetime(Timeout.InfiniteTimeSpan)`.

<!-- snippet: tests/SignWeave.Docs.Tests/Examples/dotnet/Setup.cs#message-handler -->
```csharp
public static IServiceCollection AddNotebookWithHandlers(IServiceCollection services, Uri backend)
{
    services.AddHttpClient("notebook")                                 // IHttpClientFactory
        .AddHttpMessageHandler(() => new CorrelationHandler());        // a DelegatingHandler of yours
    services.AddNotebookClient(options => options.BaseAddress = backend);
    services.AddOptions<NotebookClientOptions>()
        .Configure<IHttpMessageHandlerFactory>((options, handlers) =>
        {
            options.HttpMessageHandler = () => handlers.CreateHandler("notebook");   // REST and hubs
            options.DisposeHttpMessageHandlers = false;                            // the factory's to keep
        });
    return services;
}
```

- **A hub connection on a test server** (`TestServer.CreateHandler()` as `HttpMessageHandler`): the negotiation goes through the handler, but SignalR tries WebSockets first, which do not use it and go to the real host instead, where nothing answers; the connection falls back only after that attempt fails, seconds later, or not at all. Restrict the transports to long polling:

<!-- illustration: SignalR's own options, set through the façade's ConfigureAllHubs -->
```csharp
options.HttpMessageHandler = () => testServer.CreateHandler();
options.ConfigureAllHubs = builder => builder.Services.Configure<HttpConnectionOptions>(
    o => o.Transports = HttpTransportType.LongPolling);   // Microsoft.AspNetCore.Http.Connections(.Client)
```

  WebSockets take a proxy and client certificates from the connection's own options (`HttpConnectionOptions.Proxy`, `ClientCertificates`), not from the handler.
- The per-controller clients (`new OrdersClient(httpClient)`) are public and take an `HttpClient` of yours. It needs a `BaseAddress` to send; without one only the `…Url` methods work. The options of the façade do not apply, so the `HttpClient` has to send the token as well. An optional second parameter takes the `JsonSerializerOptions`; without it the client uses the settings read from the backend.
- **A hub's URL** is the base address plus the path of the hub's `MapHub<T>(…)` call, with the prefixes of its route groups ([what is read](hub-clients.md#what-is-read-from-a-hub)). `<Hub>Hub.Url` replaces both, `<Hub>Hub.Path` the path; a path segment of `BaseAddress` (`https://host/app/`) stays in front of the path. Where the path cannot be read (`SW3007`) and neither option is set, building the hub's connection throws and names the two options.
- Every method takes a `CancellationToken` as its last parameter.
- **Timeouts:** a method reads the whole response within `SendAsync`, so `HttpClient.Timeout` covers it, except where the response may be handed out: an operation with a file (`FileResponse`) or a body nobody declares ([A body nobody declares](responses.md#a-body-nobody-declares)) is sent with `HttpCompletionOption.ResponseHeadersRead`. There `HttpClient.Timeout` covers the headers only, and the `CancellationToken` covers the rest: the method reads an error body or the catch-all case's text with it, and stops when it is cancelled. Pass a token with a timeout (`new CancellationTokenSource(TimeSpan.FromSeconds(30)).Token`) for such an operation.

### After the disposal

`DisposeAsync()` ends the client for good. From the moment it begins (#416):

- **Every new REST call throws an `ObjectDisposedException`,** also one through a REST client that you took from the façade before, and also where the `HttpClient` is yours. Nothing is sent, and the `AccessTokenProvider` is not asked. Your `HttpClient` stays usable for everything else that sends with it. An `…Url` method of a REST client you already have still returns its URL.
- **A first use of `client.Rest`, `client.Hubs` or a hub throws it as well,** and no callback of the options runs. If the first use was before the disposal and failed, because a callback of the options threw, every later use throws that same exception again, also after the disposal.
- **A hub client that was used before throws it on every start, every stop and every call of a hub method,** as soon as the disposal reaches it: the façade ends its hubs one after the other. Once the hub's connection has ended, subscribing to an event of the hub (`On<Event>`) throws it too. `State` can still be read. `OnReconnecting`, `OnReconnected` and `OnClosed` do not throw, but a handler you add then is never called.
- **What is first used at the same time as the disposal,** on another thread, is either refused with that exception or still ended by this disposal. No connection stays open, and no `HttpClient` of the façade. The disposal does not wait for a callback that is configuring what is created (`ConfigureHttpClient`, `ConfigureJson`, a hub's `Configure`, `ConfigureAllHubs`), so such a callback may dispose the client and wait for that.
- **An `AccessTokenProvider` or an `HttpMessageHandler` that a hub connection asks may begin the disposal, but must not wait for it.** The disposal waits until the connection has its answer, so neither would ever finish.
- **An `AccessTokenProvider` that gets its token through `client.Rest` is refused too.** SignalR can ask for a new token while the disposal stops a connection, if the server no longer accepts the old one. Without a token, a connection over long polling cannot tell the server that it ends, and the server keeps it until its own timeout. In such a provider, use a REST client without the façade (such as `new AuthClient(httpClient)`).
- **A REST call that is already on its way** runs to its end if the `HttpClient` is yours. The façade disposes an `HttpClient` of its own after it has stopped the connections, and that cuts the call off: it throws a `TaskCanceledException`, or an `ObjectDisposedException` if it had not been sent yet, for example because it was waiting for the `AccessTokenProvider`.
- **A call of a hub method that is already on its way** ends with its connection. It throws a `TaskCanceledException`, although you cancelled nothing. If the connection stops just before the call is sent, SignalR throws an `InvalidOperationException` instead; that is rare.
- **A second `DisposeAsync()` does nothing and returns at once,** also while the first one is still running. To know when the client has ended, await the first. `client.DisposeAsync()` does not wait for a `client.Hubs.DisposeAsync()` that is still running either: await that one as well.

With dependency injection the container disposes the façade when it is disposed itself. A scope does not: the façade is a singleton. So do not dispose an injected client; it would end for the whole application.

**Dispose a container of your own with `await using` or `DisposeAsync()`.** ASP.NET Core and the generic host do that. The façade has no `Dispose()`, because a hub connection can only be stopped asynchronously.

- **`using var provider = services.BuildServiceProvider();` throws** an `InvalidOperationException` at its end if the façade was resolved ("type only implements IAsyncDisposable"), and that exception hides one that ended the block.
- **The container is spent then:** the façade is still connected, services created before it are not disposed, and a later `DisposeAsync()` of the container does nothing.
- **Where you cannot `await`,** block on an asynchronous disposal with a time limit, as in [End the client within a time limit](../guides/hubs.md#end-the-client-within-a-time-limit), and pass the `ServiceProvider` as the client.

Without the façade, `new <Name>HubClients(options)` follows the same rules for its hubs, and so does `client.Hubs.DisposeAsync()`, which ends the hubs and leaves `client.Rest`. `new <Name>RestClients(httpClient, json)` and the per-controller clients have no disposal: they send as long as the `HttpClient` you gave them does.

## What the project needs

- The generated project references `Microsoft.AspNetCore.SignalR.Client`, `Microsoft.Extensions.Options` and `Microsoft.Extensions.DependencyInjection.Abstractions` in version `8.0.*`, for every target framework.
- For `netstandard2.0` it also references `System.Text.Json` and `Microsoft.Bcl.AsyncInterfaces`, in version `8.0.*`.
- When the client needs `[JsonStringEnumMemberName]` for the names of an enum, those two are `9.0.*`, because the attribute needs System.Text.Json 9. That is so when the backend uses the attribute, and also when an enum has a naming policy of its own, such as from a converter on the enum. `net8.0` then references `System.Text.Json` `9.0.*` as well. `net10.0` has it in the box.
- **The versions float by default:** every restore takes the newest patch of the line, so security fixes reach you without a new release of SignWeave, and two restores on different days can take different patches. For a build that restores the same packages every time, pin them with `packageVersions` of the target in `signweave.yaml` (an exact version, a range or another floating version per package), restore with a lock file (`RestorePackagesWithLockFile`, then `RestoreLockedMode` on CI), or take the versions from the `Directory.Packages.props` of your repository with `centralPackageManagement: true` ([Target options](configuration.md#dotnet), #127). The README in the generated folder names what the project references.
- On `netstandard2.0`, `DateOnly` and `TimeOnly` are aliases of `DateTime` and `TimeSpan`. The README in the generated folder says what that means for the wire format.
- The project sets `ManagePackageVersionsCentrally` to `false` and brings a `Directory.Build.props` and a `NuGet.config` of its own, so it builds the same inside a repository with central package management. With `centralPackageManagement: true` it sets `ManagePackageVersionsCentrally` to `true` and names no versions; the repository's `Directory.Packages.props` then needs a `PackageVersion` for each of the five packages.
- **The `NuGet.config` names nuget.org only** and clears the package sources of your machine and your repository, so a private feed that needs a sign-in does not break the restore. Where packages have to come from an internal mirror, name it on the command line (`dotnet restore --source <url>`), which replaces the sources of the file; the next run overwrites an edit of the file. A `packageSourceMapping` of your machine or repository still applies.

The hub clients are described in [Hub clients](hub-clients.md), results in [Responses](responses.md), and the README that is generated into the client's folder repeats the essentials with the client's own names.
