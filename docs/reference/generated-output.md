[Documentation](../README.md) › Reference

# Generated output

What a run writes, per adapter, and how files that are no longer generated are removed ([ADR 0024](../adr/0024-generated-output-lifecycle.md)).

## Adapters at a glance

| Adapter | Output | What your project needs |
|---|---|---|
| `typescript` | `schema.ts`; `rest-client.ts`, `runtime/http-adapter.ts` and `runtime/http-client.ts` when the target has a REST client; `hub-client.ts` when the backend has hubs; `client.ts`, the entry point, when it has either | `@microsoft/signalr` (only with hubs) |
| `vue` | All of the above + `composables/use<Backend>Client.ts` / `composables/use<Resource>Client.ts` (unless `restWrappers: false`) / `composables/use<Hub>Hub.ts`; `queries.ts` with `tanstackQuery: true` | `vue` 3.3 or later, `@microsoft/signalr` (only with hubs), `@tanstack/vue-query` 5.100.11 or later (only with `tanstackQuery: true`) |
| `react` | All of the TS output + `hooks/use<Backend>Client.ts` / `hooks/use<Resource>Client.ts` (unless `restWrappers: false`) / `hooks/use<Hub>Hub.ts`; `queries.ts` with `tanstackQuery: true` | `react` 18 or later, `@microsoft/signalr` (only with hubs), `@tanstack/react-query` 5.100.11 or later (only with `tanstackQuery: true`) |
| `dotnet` | A complete project, `<RootNamespace>.csproj` (`<Name>.Client.csproj` by default), targeting `netstandard2.0` + `net8.0` + `net10.0` | Nothing: the generated project references its packages itself ([The .NET client](dotnet-client.md#what-the-project-needs)) |

## The files

**`typescript`**

| File | Contents |
|---|---|
| `schema.ts` | The types: interfaces, unions, enums. An enum is a type and a const object of the same name with its values, the wire names of a string enum or the numbers of an integer one ([Serialization](serialization.md)). |
| `rest-client.ts` | Per controller the interface `<Controller>Client`, the interface `<Controller>ClientWithUrls`, which adds [`url`](typescript-client.md#the-type-with-url) to each operation, and a factory `create<Controller>Client(adapter)`, which returns the second. Per method with query or header values the type `<Controller><Action>Params` ([The parameters of a method](typescript-client.md#the-parameters-of-a-method)). |
| `hub-client.ts` | Per hub an interface `<Hub>HubClient` and a factory `create<Hub>HubClient(connection)`. Also `refusedStatus(error)`, which gives the 401 or 403 of a refused connection ([Hub clients](hub-clients.md)), and the type `Unsubscribe`, what an `on…` method returns. Only when the backend has hubs. |
| `runtime/http-adapter.ts` | The `HttpAdapter` contract, `RequestOptions`, `FileResponse`, the arm types of a result (`ApiResponse`, `UnexpectedResponse`, …), `ok`, `expectStatus`, `isErrorOf`, `ApiError`, `ApiProblem`, `HttpOperation`, `handled`, `markHandled`, `isHandled`, and the helpers the client uses ([Taking a result apart](responses.md#taking-a-result-apart-typescript)). |
| `runtime/http-client.ts` | `createHttpAdapter`, the [adapter SignWeave ships](http-adapter.md), and the types `HttpAdapterOptions`, its options, and `ResponseContext`, what its hooks get. |
| `client.ts` | The [entry point](typescript-client.md): `create<Backend>Client(options)` and the types `<Backend>Client` and `<Backend>ClientOptions`. Where the backend has hubs it also exports the types `SharedHub` and `HubOptions`, the settings of one hub, and `trackedHubClient`, which the Vue and React wrappers use. Where the backend has REST it also exports `ok`, `expectStatus`, `isErrorOf`, `isHandled`, `handled`, `ApiError`, `ApiProblem`, `HttpOperation`, the arm types, `ResponseOf`, `SuccessStatus`, `ResponseContext` and the `<Controller><Action>Params` types. It imports `@microsoft/signalr` only when the backend has hubs. |

**The backend's types are exported by `schema.ts` only.** `client.ts` (and the Vue and React entry files) re-export the runtime's types and helpers (and `client.ts` the contents of `queries.ts`), not the types of `schema.ts`. Code that uses both imports from two paths: `import { ApiError, useHarborQueries } from "./generated/client"` and `import type { Lantern } from "./generated/schema"`.

**`vue`** and **`react`** add the entry point's provide/inject (`composables/use<Backend>Client.ts`: the plugin, `provide<Backend>Client`, `use<Backend>Client`) or context (`hooks/use<Backend>Client.ts`: `<Backend>ClientProvider`, `use<Backend>Client`), and one wrapper per controller and per hub: `composables/use<Controller>Client.ts` and `composables/use<Hub>Hub.ts` for Vue, `hooks/…` with the same names for React. The REST wrappers can be switched off ([`restWrappers`](configuration.md#vue-and-react)).

With [`tanstackQuery: true`](configuration.md#vue-and-react), both also write **`queries.ts`**, and `client.ts` exports it. It holds `create<Backend>Queries(client)`, `use<Backend>Queries()`, the type `<Backend>Queries`, and one `<Controller><Action>Variables` type per mutation that takes values. Each controller has `keys`, `queries` and `mutations` ([Use TanStack Query](../guides/tanstack-query.md)). It is the only file that imports TanStack, and it is written only when the backend has REST controllers.

**`dotnet`**

| File | Contents |
|---|---|
| `<RootNamespace>.csproj` | The project, for `netstandard2.0`, `net8.0` and `net10.0`. |
| `<Name>Client.cs` | The [façade](dotnet-client.md): `<Name>Client`, `I<Name>Client` and its `Rest` and `Hubs` groups. |
| `Options/<Name>ClientOptions.cs`, `Extensions/…` | The options, and `Add<Name>Client` for dependency injection. |
| `Contracts.cs` | The types, as records and enums. |
| `Rest/RestClients.cs`, `Hubs/HubClients.cs` | The clients per controller and per hub, and the result records. |
| `ApiResult.cs` | `ApiResult`, the base of every result, `ApiException`, `ApiProblem`, and `EnsureSuccess()` on the task a method returns ([Responses](responses.md#taking-a-result-apart-net)). Only when the target has a REST client. |
| `FileResponse.cs` | Only for a backend with downloads, or with [a body nobody declares](responses.md#a-body-nobody-declares), which may be a file. |
| `Forms.cs` | Only for a backend with form uploads. |
| `Internal/PascalCaseNamingPolicy.cs` | Only for a backend whose names are PascalCase by a policy of its own (`propertyNaming` or `enumNaming: PascalCase`, [Serialization](serialization.md)). |
| `Internal/…`, `Directory.Build.props`, `NuGet.config`, `README.md` | Polyfills for `netstandard2.0`, build settings that keep the project independent of the folder it is in, and a README for the client's users. |

- **A generated TypeScript or C# file starts with a line that names the SignWeave version,** except `Internal/GlobalUsings.cs` of the .NET client. The `README.md` of the .NET client names it in its last line; the project file, `Directory.Build.props` and `NuGet.config` do not name it. No file has a timestamp: the same input gives the same bytes, with LF line endings on every operating system.
- **A file without content is not generated.** A backend without hubs has no `hub-client.ts`, and a controller or hub without anything a client can call gets no client. A target without a REST client (a backend with hubs only, or every controller excluded) has no `rest-client.ts` and no `runtime/` folder, and no `Rest/RestClients.cs` and no `ApiResult.cs` in .NET. The .NET client keeps `Hubs/HubClients.cs` and the façade's `Rest` and `Hubs` groups in any case ([ADR 0024](../adr/0024-generated-output-lifecycle.md)).
- **Do not edit generated files.** The next run overwrites them. Hand-written files can live in the same folder, under names that no generated file has: a run overwrites a file with the name of a generated one without asking, also when it did not write that file.

**Linting and formatting.** Leave the output folder out of your lint run, as for any generated code. In the flat config that is a global ignore:

<!-- illustration: an ESLint flat config that leaves the generated folder out -->
```js
import { defineConfig, globalIgnores } from "eslint/config";
export default defineConfig([globalIgnores(["src/api/generated/"]), /* your configs */]);
```

If you lint it all the same: the generated TypeScript passes [typescript-eslint](https://typescript-eslint.io/)'s `strict` preset (`tseslint.configs.strict`) without an error or a warning, with three exceptions, shapes the output keeps on purpose. No file turns a rule off for itself (#336).

- **A type of the backend without members** is an empty `interface` (`export interface CashPayment {}`), which `no-empty-object-type` reports.
- **A generic type of the backend that does not use its type parameter** keeps the parameter, with a `_` in front (`export interface Page<_T>`), so that `Page<number>` still compiles (#301). `no-unused-vars` reports it.
- **A REST composable or hook** (`use<Controller>Client`) has two overloads, so that a call with an adapter or options that may be `undefined` does not compile ([ADR 0037](../adr/0037-typescript-client-entry-point.md), decision 8). **The entry point** (`create<Backend>Client`) of a backend with REST controllers has two as well, so that `baseUrl` may be left out next to an adapter of yours while the options type keeps it required (#360). `unified-signatures` reports them.

These rule options allow the three; other presets, such as the type-checked or stylistic ones, or rules of other plugins may report more:

<!-- illustration: the rule options that allow the three exceptions -->
```js
{ rules: {
    "@typescript-eslint/no-empty-object-type": ["error", { allowInterfaces: "always" }],
    "@typescript-eslint/no-unused-vars": ["error", { varsIgnorePattern: "^_" }],
    "@typescript-eslint/unified-signatures": ["error", { ignoreOverloadsWithDifferentJSDoc: true }],
} },
```

One rule outside the presets, `@typescript-eslint/no-redeclare`, reports an enum: its const object and its type share their name on purpose ([Serialization](serialization.md)).

A formatter is told the same way, for example with the folder in `.prettierignore`: otherwise it rewrites the files, and [`generate --check`](cli-and-msbuild.md#is-the-committed-client-up-to-date---check) reports them as changed.

## Stale files and `.signweave-manifest.json`

Every run writes `.signweave-manifest.json` into the output folder. It lists the files the run generated. The next run deletes the files that the previous manifest lists but that it no longer generates, for example the composable of a controller you excluded, or `hub-client.ts` after the last hub is gone. It also deletes directories that such a deletion leaves empty. The CLI prints `deleted <path>`; MSBuild logs it.

- Files the manifest doesn't list are never deleted, so hand-written files can live next to generated ones. Only a file with the name of a generated one is overwritten, whether or not the manifest lists it.
- The first run into a folder without a manifest deletes nothing. Files left over from an earlier version stay until you delete them once.
- If a stale file can't be deleted (e.g. it is locked), the run reports it and keeps it in the manifest, so the next run tries again.
- Commit the manifest if you commit the generated files.

The manifest is also where a program reads which version of SignWeave wrote the folder:

```json
{
  "comment": "Written by SignWeave. A later run deletes the listed files it no longer generates; other files are never touched.",
  "generatorVersion": "1.0.0-beta.3",
  "files": [
    "client.ts",
    "rest-client.ts",
    "runtime/http-adapter.ts",
    "runtime/http-client.ts",
    "schema.ts"
  ]
}
```

- **`generatorVersion`** is the version `signweave --version` prints. It is there for every adapter, from the CLI and from `SignWeave.Build`, while some files of the .NET client (the project file, `Directory.Build.props`, `NuGet.config`, `Internal/GlobalUsings.cs`) name no version themselves. The manifest of a version that did not write the key yet has none; the next run adds it.
- **The same input and the same version give the same manifest.** It has no timestamp.
