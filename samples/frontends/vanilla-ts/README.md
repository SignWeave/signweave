# SignWeave Sample — Vanilla TypeScript

A minimal Vite + TypeScript frontend for the SignWeave Delivery sample, consuming the
**SignWeave-generated TypeScript client** via the MSBuild (`Client.csproj`) generation path.

## Prerequisites

- **.NET 8 SDK** (or newer) — required by `Client.csproj` to run `dotnet build` and
  invoke the SignWeave CLI generator.
- **Node 20+** — required by Vite and the dev server.

## Running

1. Start the SampleBackend (pinned to `http://localhost:5080`):

   ```bash
   dotnet run --project ../../../samples/SampleBackend
   ```

2. In a separate terminal, start the Vite dev server:

   ```bash
   cd samples/frontends/vanilla-ts
   npm install
   npm run dev
   ```

3. Open `http://localhost:5173` in your browser.

`npm run dev` automatically runs `npm run gen-client` first (via the `predev` hook), which
calls `dotnet build Client.csproj`. That MSBuild target invokes the SignWeave CLI to
regenerate `src/generated/` from the latest backend source before Vite starts — so the
generated TS client is always fresh.

## Generated client location

The generated TypeScript client is written to `src/generated/` (gitignored).
It contains five files produced by the SignWeave TypeScript generator:

| File | Contents |
|---|---|
| `schema.ts` | All shared types (`Order`, `Restaurant*`, `Page<T>`, `PaymentMethod`, …) |
| `rest-client.ts` | `createRestaurantsClient` + `createOrdersClient` factory functions |
| `hub-client.ts` | `createOrderTrackingHubClient` factory function |
| `runtime/http-adapter.ts` | `HttpAdapter` interface, `RequestOptions`, `FileResponse` |
| `runtime/http-client.ts` | `createHttpAdapter`, the adapter on `fetch` that the screens use |

On a fresh clone, run `npm install && npm run gen-client` (or just `npm run dev`) once to
populate `src/generated/`.

## Generation path

This frontend uses the **MSBuild generation path**: `Client.csproj` is a thin build-shim
that references `SignWeave.Build` and calls the SignWeave CLI via an MSBuild `Exec` target.
This is the same pattern as the Blazor sample — it demonstrates that MSBuild integration
is not just for .NET consumers.

For the CLI generation path (`signweave generate …`) see the Vue and React samples.

For a fuller explanation of both paths see
[`../../../docs/quickstart.md`](../../../docs/quickstart.md).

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
