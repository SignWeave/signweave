# SignWeave Quickstart

This page used to be the whole documentation. It has been split up:

- **New here?** Start with [Getting started](getting-started.md): from an ASP.NET backend to the first typed call, per target.
- **Looking for how to do something?** See the [guides](README.md#guides).
- **Looking something up?** See the [reference](README.md#reference), or the table below.

The overview of everything is [docs/README.md](README.md).

## Where each section went

Links to a section of the old page still arrive here, at the row of that section.

| Section of the old quickstart | Now in |
|---|---|
| <a id="prerequisites"></a>Prerequisites | [getting-started.md](getting-started.md#what-you-need) |
| <a id="getting-the-packages"></a>Getting the packages | [reference/cli-and-msbuild.md](reference/cli-and-msbuild.md#getting-the-packages) |
| <a id="option-a--cli-dotnet-tool"></a>Option A: CLI (dotnet tool) | [reference/cli-and-msbuild.md](reference/cli-and-msbuild.md#the-cli) |
| <a id="option-b--msbuild-build-integrated"></a>Option B: MSBuild (build-integrated) | [reference/cli-and-msbuild.md](reference/cli-and-msbuild.md#msbuild-signweavebuild) |
| <a id="available-signweavebackend-metadata"></a>`SignWeaveBackend` metadata | [reference/cli-and-msbuild.md](reference/cli-and-msbuild.md#signweavebackend-metadata) |
| <a id="configuring-filters-and-renames-signweaveyaml"></a>Configuring filters and renames (`signweave.yaml`) | [reference/configuration.md](reference/configuration.md#filters-include-and-exclude) |
| <a id="leaving-out-single-controllers-and-hubs"></a>Leaving out single controllers and hubs | [reference/configuration.md](reference/configuration.md#leaving-out-single-controllers-and-hubs) |
| <a id="lower-case-paths-routeoptionslowercaseurls"></a>Lower-case paths (`routeOptions.lowercaseUrls`) | [reference/routes-and-url-values.md](reference/routes-and-url-values.md#lower-case-paths-routeoptionslowercaseurls) |
| <a id="consumers-name-adapter-output"></a>Consumers: `name`, `adapter`, `output` | [reference/configuration.md](reference/configuration.md#targets-name-adapter-output) |
| <a id="name-collisions"></a>Name collisions | [reference/configuration.md](reference/configuration.md#name-collisions) |
| <a id="target-options-options"></a>Target options (`options:`) | [reference/configuration.md](reference/configuration.md#target-options-options) |
| <a id="dotnet"></a>Target options of `dotnet` | [reference/configuration.md](reference/configuration.md#dotnet) |
| <a id="vue-and-react"></a>Target options of `vue` and `react` | [reference/configuration.md](reference/configuration.md#vue-and-react) |
| <a id="validation"></a>Validation of target options | [reference/configuration.md](reference/configuration.md#validation) |
| <a id="what-a-rest-method-returns"></a>What a REST method returns | [reference/responses.md](reference/responses.md#what-a-rest-method-returns) |
| <a id="the-net-client-one-façade"></a>The .NET client: one façade | [reference/dotnet-client.md](reference/dotnet-client.md#the-net-client) |
| <a id="hub-clients"></a>Hub clients | [reference/hub-clients.md](reference/hub-clients.md#hub-clients) |
| <a id="route-parameters"></a>Route parameters | [reference/routes-and-url-values.md](reference/routes-and-url-values.md#path-parameters) |
| <a id="query-objects-fromquery-on-an-object"></a>Query objects (`[FromQuery]` on an object) | [reference/routes-and-url-values.md](reference/routes-and-url-values.md#query-objects-fromquery-on-an-object) |
| <a id="request-and-response-shapes"></a>Request and response shapes | [reference/request-and-response-shapes.md](reference/request-and-response-shapes.md#request-and-response-shapes) |
| <a id="optional-fields"></a>Optional fields | [reference/request-and-response-shapes.md](reference/request-and-response-shapes.md#optional-fields) |
| <a id="401-and-403-from-authorize"></a>401 and 403 from `[Authorize]` | [reference/responses.md](reference/responses.md#401-and-403-from-authorize) |
| <a id="authorization-without-an-attribute"></a>Authorization without an attribute | [reference/responses.md](reference/responses.md#authorization-without-an-attribute) |
| <a id="error-bodies-problemdetails"></a>Error bodies (`ProblemDetails`) | [reference/responses.md](reference/responses.md#error-bodies-problemdetails) |
| <a id="empty-errors-filled-by-status-code-pages"></a>Empty errors filled by status code pages | [reference/responses.md](reference/responses.md#empty-errors-filled-by-status-code-pages) |
| <a id="a-status-the-operation-does-not-declare"></a>A status the operation does not declare | [reference/responses.md](reference/responses.md#a-status-the-operation-does-not-declare) |
| <a id="one-error-body-for-the-whole-api"></a>One error body for the whole API | [reference/responses.md](reference/responses.md#one-error-body-for-the-whole-api) |
| <a id="response-annotations-producesresponsetype"></a>Response annotations (`[ProducesResponseType]`) | [reference/responses.md](reference/responses.md#response-annotations-producesresponsetype) |
| <a id="the-typescript-httpadapter"></a>The TypeScript `HttpAdapter` | [reference/http-adapter.md](reference/http-adapter.md#the-typescript-http-adapter) |
| <a id="aborting-a-request"></a>Aborting a request | [reference/http-adapter.md](reference/http-adapter.md#aborting-a-request) |
| <a id="a-token-for-some-clients-only"></a>A token for some clients only | [reference/http-adapter.md](reference/http-adapter.md#a-token-for-some-clients-only) |
| <a id="writing-your-own-adapter"></a>Writing your own adapter | [reference/http-adapter.md](reference/http-adapter.md#writing-your-own-adapter) |
| <a id="file-downloads"></a>File downloads | [reference/files.md](reference/files.md#file-downloads) |
| <a id="file-uploads"></a>File uploads | [reference/files.md](reference/files.md#file-uploads) |
| <a id="streams"></a>Streams | [reference/hub-clients.md](reference/hub-clients.md#streams) |
| <a id="warnings-and-ci"></a>Warnings and CI | [reference/cli-and-msbuild.md](reference/cli-and-msbuild.md#warnings) |
| <a id="is-the-committed-client-up-to-date"></a>Is the committed client up to date? | [reference/cli-and-msbuild.md](reference/cli-and-msbuild.md#is-the-committed-client-up-to-date---check) |
| <a id="typedresults-and-results-in-controllers-two-json-option-sets"></a>`TypedResults` and `Results<…>` in controllers: two JSON option sets | [reference/serialization.md](reference/serialization.md#typedresults-and-results-in-controllers-two-json-option-sets) |
| <a id="forcing-the-rest-json-options-escape-hatch"></a>Forcing the REST JSON options (escape hatch) | [reference/serialization.md](reference/serialization.md#forcing-the-rest-json-options-escape-hatch) |
| <a id="stale-files-and-signweave-manifestjson"></a>Stale files and `.signweave-manifest.json` | [reference/generated-output.md](reference/generated-output.md#stale-files-and-signweave-manifestjson) |
| <a id="targets-at-a-glance"></a>Targets at a glance | [reference/generated-output.md](reference/generated-output.md#adapters-at-a-glance) |
| <a id="troubleshooting"></a>Troubleshooting | [reference/troubleshooting.md](reference/troubleshooting.md#troubleshooting) |
| <a id="where-next"></a>Where next | [README.md](README.md) |
