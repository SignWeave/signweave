# SignWeave Sample Frontends

Five client apps. Four implement the same five screens (Restaurants → Details → Checkout → Order Tracking → Orders) against `../SampleBackend/`, one per target. The fifth, `auth-vue`, signs in against `../SampleAuthBackend/` and shows bearer-token authentication for REST and a hub. All use a SignWeave-generated client.

| Frontend | Target | Generation path |
|---|---|---|
| [blazor/](blazor/README.md) | `dotnet` | `client-shim/Client.csproj` (MSBuild) |
| [vanilla-ts/](vanilla-ts/README.md) | `typescript` | `Client.csproj` (MSBuild) |
| [vue/](vue/README.md) | `vue` | `signweave generate` (CLI) |
| [react/](react/README.md) | `react` | `signweave generate` (CLI) |
| `auth-vue/` | `vue` | `signweave generate` (CLI), against `SampleAuthBackend` |

## Running

1. Start the backend (pinned to `http://localhost:5080`):

   ```bash
   dotnet run --project ../SampleBackend
   ```

2. Pick a frontend and follow its README.

`auth-vue` has no README of its own. Start its backend with `dotnet run --project ../SampleAuthBackend` (it listens on `http://localhost:5081`), then run `npm install` and `npm run dev` in `auth-vue/` and open `http://localhost:5180`. Its `gen-client` script needs the SignWeave CLI, as the Vue sample does.

| Frontend | Dev server |
|---|---|
| vanilla-ts | `http://localhost:5173` |
| vue | `http://localhost:5174` |
| react | `http://localhost:5175` |
| blazor | `http://localhost:5176` |
| auth-vue | `http://localhost:5180` |

## Visual parity

Colours, spacing, typography, and badge colours are captured in [`../../docs/samples-style-tokens.md`](../../docs/samples-style-tokens.md). The four delivery frontends mirror them so only the tech stack underneath changes.
