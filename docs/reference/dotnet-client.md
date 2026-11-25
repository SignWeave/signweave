[Documentation](../README.md) › Reference

# The .NET client

The `dotnet` adapter generates a class library. `<Name>Client` is its way in (ADR 0012); `<Name>` is the backend project's name, or the `clientName` target option. In the examples the backend project is called `Notebook`.

<!-- snippet: tests/SignWeave.Docs.Tests/Examples/dotnet/Setup.cs#setup-usings -->
```csharp
using Microsoft.Extensions.DependencyInjection;
using Notebook.Client;
using Notebook.Client.Extensions;
using Notebook.Client.Options;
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
        var status = await client.Rest.Status.GetAsync();          // ServiceStatus
        return $"Version {status.Version}, {status.Notes} notes";
    }
    catch (HttpRequestException e)
    {
        return $"The backend answered {(int?)e.StatusCode}";       // a status that is not 2xx
    }
}
```

## Namespaces

`<Root>` is the root namespace: `<Backend>.Client`, or the `rootNamespace` target option. A file that uses the client needs a `using` for each namespace it takes a type from.

| Namespace | What is in it |
|---|---|
| `<Root>` | The façade `<Name>Client` and `I<Name>Client`; `FileResponse` and `FileUpload`. |
| `<Root>.Contracts` | The types of the backend, as records and enums. |
| `<Root>.Rest` | The REST clients and their interfaces, the result records (`<Controller><Action>Result`) and the form records (`<Controller><Action>Form`). |
| `<Root>.Hubs` | The hub clients and their interfaces. |
| `<Root>.Options` | `<Name>ClientOptions`. |
| `<Root>.Extensions` | `Add<Name>Client`. |

**Names that are C# keywords.** A backend can call a type, a member, an enum member, a type parameter, a parameter or a controller `@class`, `@default` or `@event`. The client declares and uses such a name with its `@`, so it is the same identifier (`Status.@default`, `client.@event`), and the name on the wire is the one without the `@`. A name that is put together from one needs none: `eventClient`, `classResult`. A type named `file`, `required`, `scoped` or `record`, which C# refuses or warns about as a type's name, gets its `@` as well.

## Method names

A method of a REST client or of a hub client has the name of its action or hub method with the suffix `Async`, once: `Get` is `GetAsync`, and an action that is called `GetAsync` already is `GetAsync` too, not `GetAsyncAsync`.

- **Two actions of one controller that differ only in the suffix** (`Get` and `GetAsync`) would be one method. Generation fails with the name-collision error; give one of them another name with `[ClientRename]`, which can be scoped to this target (`Targets = new[] { "dotnet" }`).
- **The types named after an action keep its name:** the result record of `FindAsync` is `<Controller>FindAsyncResult`.
- **A hub is invoked under the method's own name,** whatever the client method is called.
## The façade and its options

- **`client.Rest.<Controller>`** is the REST client of one controller, **`client.Hubs.<Hub>`** the client of one hub. Both are created on first use.
- The façade owns one `HttpClient` and one connection per hub. Disposing it stops the connections.

| Option (`<Name>ClientOptions`) | What it does |
|---|---|
| `BaseAddress` | The backend's address. Required. Write it with a trailing `/` when it has a path (`https://example.com/api/`): REST paths are appended as relative URLs. |
| `AccessTokenProvider` | `Func<CancellationToken, Task<string?>>`: the bearer token, or `null` for none. It is asked for every REST request that has no `Authorization` header yet, and by a hub connection when it connects. |
| `ConfigureJson` | Changes the `JsonSerializerOptions` of the REST clients. They start with the property naming policy and the enum format SignWeave read from the backend. |
| `ConfigureHttpClient` | Changes the `HttpClient` after it is created: a timeout, default headers such as an API key. |
| `ConfigureAllHubs` | Changes the `IHubConnectionBuilder` of every hub. |
| `<Hub>Hub.Path` | The hub's path behind `BaseAddress`, in place of the path read from the backend's `MapHub` call. With or without a leading `/`. What is no path behind the base address throws an `ArgumentException` that points to `Url` when the hub's connection is built (#255): an absolute URL (`scheme://…`), a URL without its scheme (`//host/hub`), an empty `Path`. A `:` elsewhere is part of the path (`/hubs/a:b`). |
| `<Hub>Hub.Url` | The hub's URL, in place of `BaseAddress` and the path: for a hub on another host or behind a prefix of its own. A relative URL is resolved against `BaseAddress` as a link is (RFC 3986): against `https://host/app/`, `hubs/chat` is `https://host/app/hubs/chat`, but against `https://host/app` (no trailing slash) it is `https://host/hubs/chat`, and `/hubs/chat` is that against either. For a hub behind the base address, `Path` is the safer option: it always goes behind the whole base address. |
| `<Hub>Hub.AutoReconnect` | `true` by default: that hub's connection uses SignalR's `WithAutomaticReconnect()`. |
| `<Hub>Hub.Configure` | Changes the `IHubConnectionBuilder` of that hub. It runs before `ConfigureAllHubs`. |

- **Cookies and API keys** have no option of their own; set them in `ConfigureHttpClient` and in a hub's `Configure`.
- **The message handler is fixed:** the façade creates its `HttpClient` on an `HttpClientHandler` itself. `IHttpClientFactory` and handlers of your own cannot be plugged in yet (#89). The per-controller clients (`new OrdersClient(httpClient)`) are public and take any `HttpClient`.
- **A hub's URL** is the base address plus the path of the hub's `MapHub<T>(…)` call, with the prefixes of its route groups ([what is read](hub-clients.md#what-is-read-from-a-hub)). `<Hub>Hub.Url` replaces both, `<Hub>Hub.Path` the path; a path segment of `BaseAddress` (`https://host/app/`) stays in front of the path. Where the path cannot be read (`SW3007`) and neither option is set, building the hub's connection throws and names the two options.
- Every method takes a `CancellationToken` as its last parameter.

## What the project needs

- The generated project references `Microsoft.AspNetCore.SignalR.Client`, `Microsoft.Extensions.Options` and `Microsoft.Extensions.DependencyInjection.Abstractions` in version `8.0.*`, for every target framework.
- For `netstandard2.0` it also references `System.Text.Json` and `Microsoft.Bcl.AsyncInterfaces`, in version `8.0.*`.
- When the backend uses `[JsonStringEnumMemberName]`, which needs System.Text.Json 9, those two are `9.0.*`, and `net8.0` references `System.Text.Json` `9.0.*` as well. `net10.0` has it in the box.
- **The versions float by default:** every restore takes the newest patch of the line, so security fixes reach you without a new release of SignWeave, and two restores on different days can take different patches. For a build that restores the same packages every time, pin them with `packageVersions` of the target in `signweave.yaml` (an exact version, a range or another floating version per package), restore with a lock file (`RestorePackagesWithLockFile`, then `RestoreLockedMode` on CI), or take the versions from the `Directory.Packages.props` of your repository with `centralPackageManagement: true` ([Target options](configuration.md#dotnet), #127). The README in the generated folder names what the project references.
- On `netstandard2.0`, `DateOnly` and `TimeOnly` are aliases of `DateTime` and `TimeSpan`. The README in the generated folder says what that means for the wire format.
- The project sets `ManagePackageVersionsCentrally` to `false` and brings a `Directory.Build.props` and a `NuGet.config` of its own, so it builds the same inside a repository with central package management. With `centralPackageManagement: true` it sets it to `true` and names no versions; the repository's `Directory.Packages.props` then needs a `PackageVersion` for each of the five packages.

The hub clients are described in [Hub clients](hub-clients.md), results in [Responses](responses.md), and the README that is generated into the client's folder repeats the essentials with the client's own names.
