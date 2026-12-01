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

`auth-vue` has no README of its own. Start its backend with `dotnet run --project ../SampleAuthBackend` (it listens on `http://localhost:5081`), then run `npm install` and `npm run dev` in `auth-vue/` and open `http://localhost:5180`. Its `gen-client` script needs the SignWeave CLI, as the Vue sample does. Sign in as `demo` with the password `demo`, a local demo value of the sample backend. The app has one client: a wrong password is the 401 arm of the sign-in, which the page shows, and a 401 of a protected call ends the session (`onUnauthorized` in `src/main.ts`).

| Frontend | Dev server |
|---|---|
| vanilla-ts | `http://localhost:5173` |
| vue | `http://localhost:5174` |
| react | `http://localhost:5175` |
| blazor | `http://localhost:5176` |
| auth-vue | `http://localhost:5180` |

## All at once with Docker

[`../compose.yaml`](../compose.yaml) builds and starts both backends and all five frontends with one command, from `samples/`:

```bash
docker compose up --build
```

Nothing but Docker is needed: the images publish the backends, generate each client with the CLI from this repository's source and build the frontends ([`../Dockerfile`](../Dockerfile)). Each frontend is served by nginx, unprivileged, and the backends run as the non-root user of the ASP.NET image; nginx forwards the backend's paths as the Vite dev server does, so the page and the API share an origin. The ports are those of the development setup plus 10000, so both can run at once, and listen on `127.0.0.1` only.

| What | URL |
|---|---|
| vanilla-ts | `http://localhost:15173` |
| vue | `http://localhost:15174` |
| react | `http://localhost:15175` |
| blazor | `http://localhost:15176` |
| auth-vue | `http://localhost:15180`: the user `demo` with the password `demo` signs in (a local demo value; any user name works with it, and the hub pushes to `demo`); a wrong password shows the sign-in's 401 |
| SampleBackend | `http://localhost:15080/healthz` |
| SampleAuthBackend | `http://localhost:15081/healthz` |

`docker compose up` waits for each backend's health check before it starts the frontends that use it; `docker compose down` stops and removes everything. The token key of SampleAuthBackend is the development key in its source; nothing else is configured.

## Visual parity

Colours, spacing, typography, and badge colours are captured in [`../../docs/samples-style-tokens.md`](../../docs/samples-style-tokens.md). The four delivery frontends mirror them so only the tech stack underneath changes.
