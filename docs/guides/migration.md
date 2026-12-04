[Documentation](../README.md) › Guides

# Move to a generated client step by step

A project with a hand-written client does not have to switch in one go. Generate for the whole backend, leave out what the hand-written client still covers, and take controllers off that list one at a time. This guide applies to every target.

## 1. Generate next to what you have

Generated files and hand-written files can share a folder: SignWeave only ever deletes files it wrote itself, which it tracks in `.signweave-manifest.json` in the output folder. A folder of its own is still easier to tell apart:

```yaml
targets:
  - name: web
    adapter: vue
    output: web/src/generated
```

```bash
signweave generate --project src/Backend/Backend.csproj --config signweave.yaml
```

## 2. Leave out the controllers you have not moved yet

A pattern in `exclude` is matched against the full name of a type, so it can name one controller or hub as well as a namespace:

```yaml
targets:
  - name: web
    adapter: vue
    output: web/src/generated
    exclude:
      - "MyCompany.Api.OrdersController"     # still called through the hand-written client
      - "MyCompany.Api.Legacy.**"            # and so is everything in this namespace
```

- **The types of an excluded controller go with it** when nothing else in the client uses them. If the hand-written client still needs one, keep it with `[ClientInclude]` on the type, or with an `include` entry that is the type's full name.
- **Prefer `exclude` to `include` for this.** An `include` list applies to types as well: a list that names only controllers leaves their types out, and the client then has `unknown` where they were (warning `SW4002`).
- **In the source instead of the config:** `[ClientExclude]` on a controller, a hub, an action or a hub method, for every target or for the ones its `Targets` names.

Move a controller by deleting its line and generating again. The next run adds its client and its types. In the other direction, a controller you exclude again loses its files: the run deletes what it generated before and no longer does.

## 3. Vue and React: leave out the REST wrappers if you do not use them

The `vue` and `react` adapters generate a composable or a hook per controller. A project that creates its clients elsewhere, in stores for example, calls `create<Controller>Client(adapter)` from `rest-client.ts` itself and has no use for them:

```yaml
targets:
  - name: web
    adapter: vue
    output: web/src/generated
    options:
      restWrappers: false
```

The hub composables and hooks are generated either way, and nothing else in the output changes.

## 4. Keep the HTTP code you have, if you want

The TypeScript clients send through an `HttpAdapter`. If the project already has an HTTP layer with its interceptors, wrap it in an adapter instead of replacing it: the interface has one method ([Writing your own adapter](../reference/http-adapter.md#writing-your-own-adapter)). The clients you move then go through the same code as the ones you have not moved.

A hand-written client often returns the data and throws for an error status. A generated TypeScript method returns a result instead. Wrap the call in `ok()` to keep the old behaviour at a call site: `await ok(client.rest.orders.get(id))` gives the body or throws an `ApiError` ([The value or an error](responses.md#the-value-or-an-error)). In .NET, `EnsureSuccess()` does the same: `await client.Rest.Orders.GetAsync(id).EnsureSuccess()` gives the value or throws an `ApiException`, which is an `HttpRequestException` ([The value or an exception](responses.md#the-value-or-an-exception)). A call you do not change may still compile and stop reporting errors; [Calls that compile but act differently](../reference/responses.md#calls-that-compile-but-act-differently) shows how to find them.

The .NET per-controller clients are public for the same purpose: `new OrdersClient(httpClient)` takes any `HttpClient`, next to or instead of the façade.

## 5. Names that clash

A generated type has its C# name without the namespace. Two types of the same name, which a hand-written client may have told apart by hand, fail the generation with one error that lists every clash. Rename one side with `[ClientRename("…")]`, for all targets or for one ([Name collisions](../reference/configuration.md#name-collisions)).

## 6. Make the build watch it

Once a part of the client is generated, let CI fail when it falls behind the backend: [Gate CI](ci.md).

## See also

- [Filters](../reference/configuration.md#filters-include-and-exclude) and [Leaving out single controllers and hubs](../reference/configuration.md#leaving-out-single-controllers-and-hubs).
- [Stale files](../reference/generated-output.md#stale-files-and-signweave-manifestjson): what a run deletes, and what it never touches.
