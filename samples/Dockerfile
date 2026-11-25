# syntax=docker/dockerfile:1
# The images of the Docker demo (compose.yaml next to this file). The build context is the
# repository root: the backends are published from it, and the clients are generated with the
# CLI from its source, as the samples do in the repository. Each image is one target:
#   backend       a sample backend (PROJECT), published with dotnet publish, run as the
#                 non-root user of the ASP.NET image
#   vite          a Vite frontend (FRONTEND), its client generated with the CLI (BACKEND,
#                 GENERATE), built with Vite and served by unprivileged nginx on port 8080,
#                 which forwards the backend's paths (BACKEND_URL, BACKEND_PATHS) so that the
#                 page and the API share an origin
#   blazor        the Blazor WebAssembly sample, published and served the same way

FROM mcr.microsoft.com/dotnet/sdk:10.0 AS sdk
ENV DOTNET_NOLOGO=true DOTNET_CLI_TELEMETRY_OPTOUT=true
WORKDIR /repo
COPY . .

# ── Backends ─────────────────────────────────────────────────────────────────────────────────

FROM sdk AS backend-build
ARG PROJECT
RUN dotnet publish "samples/${PROJECT}/${PROJECT}.csproj" -c Release -o /app

FROM mcr.microsoft.com/dotnet/aspnet:10.0-alpine AS backend
ARG PROJECT
ENV PROJECT=${PROJECT}
WORKDIR /app
COPY --from=backend-build /app .
EXPOSE 8080
# The non-root user the ASP.NET images define.
USER $APP_UID
HEALTHCHECK --interval=5s --timeout=3s --retries=30 CMD wget -qO- http://127.0.0.1:8080/healthz || exit 1
ENTRYPOINT ["sh", "-c", "exec dotnet \"${PROJECT}.dll\""]

# ── Vite frontends ───────────────────────────────────────────────────────────────────────────

# The generator reads the projects the backend references from their compiled assemblies, so
# the backend is built first.
FROM sdk AS client
ARG BACKEND
ARG GENERATE
RUN dotnet build "samples/${BACKEND}/${BACKEND}.csproj" \
 && dotnet run --project src/SignWeave.Cli -- generate --project "samples/${BACKEND}/${BACKEND}.csproj" ${GENERATE}

FROM node:22-alpine AS vite-build
ARG FRONTEND
WORKDIR /repo/samples/frontends/${FRONTEND}
COPY samples/frontends/${FRONTEND}/package.json samples/frontends/${FRONTEND}/package-lock.json ./
RUN npm ci
COPY samples/frontends/${FRONTEND}/ ./
COPY --from=client /repo/samples/frontends/${FRONTEND}/src/generated ./src/generated
# --ignore-scripts skips the prebuild hook, which would generate again with an installed CLI.
RUN npm run build --ignore-scripts

FROM nginxinc/nginx-unprivileged:1.27-alpine AS vite
ARG FRONTEND
COPY samples/docker/nginx.conf.template /etc/nginx/templates/default.conf.template
COPY --from=vite-build /repo/samples/frontends/${FRONTEND}/dist /usr/share/nginx/html
HEALTHCHECK --interval=5s --timeout=3s --retries=30 CMD wget -qO- http://127.0.0.1:8080/healthz || exit 1

# ── Blazor ───────────────────────────────────────────────────────────────────────────────────

# The project generates its client through client-shim/ when it is built (the in-repo path).
# "Backend": "/" makes the client call the page's own origin, which nginx forwards. The file is
# written before publishing: the app loads only the settings files its boot manifest lists.
FROM sdk AS blazor-build
RUN printf '{ "Backend": "/" }\n' > samples/frontends/blazor/wwwroot/appsettings.json \
 && dotnet build samples/SampleBackend/SampleBackend.csproj \
 && dotnet publish samples/frontends/blazor/SampleBackend.Blazor.csproj -c Release -o /out

FROM nginxinc/nginx-unprivileged:1.27-alpine AS blazor
COPY samples/docker/nginx.conf.template /etc/nginx/templates/default.conf.template
COPY --from=blazor-build /out/wwwroot /usr/share/nginx/html
HEALTHCHECK --interval=5s --timeout=3s --retries=30 CMD wget -qO- http://127.0.0.1:8080/healthz || exit 1
