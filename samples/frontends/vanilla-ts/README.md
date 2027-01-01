# SignWeave Sample — Vanilla TypeScript

A minimal Vite + TypeScript frontend for the SignWeave Delivery sample, consuming the
**SignWeave-generated TypeScript client** via the MSBuild (`Client.csproj`) generation path.

## Prerequisites

- **.NET 10 SDK** — required by `Client.csproj`, which runs the generator, and by the backend.
- **Node.js 20.19 or later, or 22.12 or later** — for the Vite dev server (Vite 8)

The commands below are run from this folder (`samples/frontends/vanilla-ts`).

## Running

1. Start the SampleBackend (pinned to `http://localhost:5080`):

   ```bash
   dotnet run --project ../../SampleBackend
   ```

2. In a separate terminal, start the Vite dev server:

   ```bash
   npm install
   npm run dev
   ```

3. Open `http://localhost:5173` in your browser.

`npm run dev` automatically runs `npm run gen-client` first (via the `predev` hook), which
calls `dotnet build Client.csproj`. That build regenerates `src/generated/` from the latest
backend source before Vite starts, so the generated TS client is always fresh.

## Generated client location

The generated TypeScript client is written to `src/generated/` (gitignored).
It contains six files produced by the SignWeave TypeScript generator, and `.signweave-manifest.json`,
the list of them:

| File | Contents |
|---|---|
| `schema.ts` | All shared types (`Order`, `Restaurant*`, `Page<T>`, `PaymentMethod`, …) |
| `rest-client.ts` | One `create<Controller>Client` factory function per controller; the app uses `createRestaurantsClient` and `createOrdersClient`, the e2e wire tests the others |
| `hub-client.ts` | `createOrderTrackingHubClient` factory function |
| `client.ts` | `createSampleBackendClient`, the entry point over all clients; this app creates its clients from the factories instead |
| `runtime/http-adapter.ts` | `HttpAdapter` interface, `RequestOptions`, `FileResponse` |
| `runtime/http-client.ts` | `createHttpAdapter`, the adapter on `fetch` that the screens use |

On a fresh clone, run `npm install && npm run gen-client` (or just `npm run dev`) once to
populate `src/generated/`.

## Generation path

This frontend uses the **MSBuild generation path**: `Client.csproj` is a thin build-shim
with a `SignWeaveBackend` item. It has two modes:

- **Outside this repository** (`SignWeaveAsRepoConsumer` is not `true`) it references the
  `SignWeave.Build` package, whose task generates inside the build.
- **Inside this repository** `samples/frontends/Directory.Build.props` sets
  `SignWeaveAsRepoConsumer` to `true`, and the shim runs the CLI from source with an MSBuild
  `Exec` (`dotnet run --project src/SignWeave.Cli -- generate …`), so a change to a generator
  shows up without packing.

This is the same pattern as the Blazor sample — it demonstrates that MSBuild integration
is not just for .NET consumers.

For the CLI generation path (`signweave generate …`) see the Vue and React samples.

Both paths are described in [CLI and MSBuild](../../../docs/reference/cli-and-msbuild.md).

## Building for production

```bash
npm run build   # runs gen-client first, then vite build → dist/
```

## Proxy

In development, Vite proxies `/restaurants`, `/orders`, `/healthz`, and `/hubs` to
`http://localhost:5080`, so all API calls go same-origin — no CORS in the browser.

## Playwright e2e

End-to-end tests live in `e2e/`. To run them:

```bash
npx playwright install chromium
npm run test:e2e
```

The tests require both the backend and the Vite dev server to be running (the
Playwright config starts them automatically via `webServer`).
