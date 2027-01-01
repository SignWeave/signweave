[Documentation](../README.md) › Guides

# Move to a generated client step by step

A project with a hand-written client does not have to switch in one go. Generate for the whole backend, leave out what the hand-written client still covers, and take controllers off that list one at a time. This guide applies to every target.

## 1. Generate next to what you have

Generated files and hand-written files can share a folder: SignWeave only ever deletes files it wrote itself, which it tracks in `.signweave-manifest.json` in the output folder. It does overwrite a file of yours that has the name of a generated one, such as `client.ts` or `schema.ts`, without asking ([the files](../reference/generated-output.md#the-files)). A folder of its own is safer, and easier to tell apart:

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

- **The types of an excluded controller go with it** when nothing else in the client uses them. If the hand-written client still needs one, keep it with `[ClientInclude]` on the type. In the config, an `include` entry that is the type's full name does the same, but an `include` list leaves out everything it does not name, so it needs an entry for the rest of the backend as well: `include: ["**", "MyCompany.Api.Order"]`. Such an entry does not bring back a type that a pattern in `exclude` matches; `[ClientInclude]` does.
- **Prefer `exclude` to `include` for this.** An `include` list applies to types as well: a list that names only controllers leaves their types out, and the client then has `unknown` (TypeScript) or `object` (.NET) where they were (warning `SW4002`).
- **In the source instead of the config:** `[ClientExclude]` on a controller, a hub, an action or a hub method, for every target or for the ones its `Targets` names.

Move a controller by deleting its line and generating again. The next run adds its client and its types. In the other direction, a controller you exclude again leaves the client, with the types nothing else uses. Where it had a file of its own (the composable of `vue`, the hook of `react`), the run deletes that file.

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

The TypeScript clients send through an `HttpAdapter`. If the project already has an HTTP layer with its interceptors, wrap it in an adapter instead of replacing it: the interface has one required method, `request`, and two optional ones, `url` and `sessionChanged` ([Writing your own adapter](../reference/http-adapter.md#writing-your-own-adapter)). The clients you move then go through the same code as the ones you have not moved.

A hand-written client often returns the data and throws for an error status. A generated TypeScript method returns a result instead. Wrap the call in `ok()` to keep the old behaviour at a call site: `await ok(client.rest.orders.get(id))` gives the body or throws an `ApiError` ([The value or an error](responses.md#the-value-or-an-error)). In .NET, `EnsureSuccess()` does the same: `await client.Rest.Orders.GetAsync(id).EnsureSuccess()` gives the value or throws an `ApiException`, which is an `HttpRequestException` ([The value or an exception](responses.md#the-value-or-an-exception)). A call you do not change may still compile and stop reporting errors, above all one whose value you do not use, such as `await client.rest.orders.cancel(id)`. In TypeScript, search for the calls of the client without `ok(`; for .NET, [Calls that compile but act differently](../reference/responses.md#calls-that-compile-but-act-differently) shows how to find them.

The .NET per-controller clients are public for the same purpose: `new OrdersClient(httpClient)` takes an `HttpClient` of yours, next to or instead of the façade. The options of the façade do not apply to it: the `HttpClient` needs a `BaseAddress` and has to send the token itself ([The façade and its options](../reference/dotnet-client.md#the-façade-and-its-options)).

## 5. Names that clash

A generated type has its C# name without the namespace. Two types of the same name, which a hand-written client may have told apart by hand, fail the generation with one error that lists every clash. Rename one side with `[ClientRename("…")]`, for all targets or for one ([Name collisions](../reference/configuration.md#name-collisions)).

## 6. Make the build watch it

Once a part of the client is generated, let CI fail when it falls behind the backend: [Gate CI](ci.md).

## Update TypeScript calls from 1.0.0-beta.2 or earlier

This section is for a project that already has a generated TypeScript client (`typescript`, `vue` or `react`). Up to 1.0.0-beta.2 a method took each query value and each header value as a parameter by position. It now takes them as one object ([The parameters of a method](../reference/typescript-client.md#the-parameters-of-a-method), and [ADR 0044](../adr/0044-params-object.md) for the reasons). The requests for the same values are the same, and this change does not concern the .NET client and the hub clients. A second change concerns what a method returns, at the end of this section.

| Before | After |
|---|---|
| `notes.copy(id, 2)` | `notes.copy(id, { count: 2 })` |
| `notes.copy(id, undefined, "Milk")` | `notes.copy(id, { title: "Milk" })` |
| `notes.copy(id, undefined, undefined, key)`, with a header value | `notes.copy(id, { key })` |
| `notes.copy(id, 2, undefined, undefined, { signal })` | `notes.copy(id, { count: 2 }, { signal })` |
| `notes.copy(id, undefined, undefined, undefined, { signal })` | `notes.copy(id, undefined, { signal })` |

1. Generate, and run the type check of the frontend. A call that passes a query or header value by position is an error, except for the three kinds in step 3, and so is one that passes `{ signal }` in the place of the object.
2. Write each value as a member with the name of the action's parameter, and drop the `undefined` placeholders.
3. **Look by hand at the calls of three kinds of action.** An old call can compile there and send something else:
   - **Every query and header value is optional, and one is a dictionary.** TypeScript accepts a variable of a dictionary type (`Record<string, string>`) in the place of such an object, and in the place of `options`. `notes.list(labels)` and `notes.list(undefined, labels)` compile and send no entry of `labels`, so a filter is gone and the answer has everything. Write `notes.list({ labels })`.
   - **Every query and header value is optional, and one is called `length`.** TypeScript accepts a text or an array in the place of such an object, because it has a `length` itself: `notes.list("open")` compiles and sends `?length=4`.
   - **A query value is required, and the body has no known type** (`JsonElement` or `object` in the backend, `unknown` in the client). The value stood before the body and stands behind it now. `notes.importDocument("Report", content)` compiles where `content` is a variable with a `title` of its own, and sends `"Report"` as the body. Write `notes.importDocument(content, { title: "Report" })`.

- **The parameters stay** for a call with nothing but route values, a body, a form or a query object.
- **What is newer than 1.0.0-beta.2** takes the same object: `notes.copy.url(id, { count: 2 })` and, with `tanstackQuery: true`, `q.orders.queries.list({ pageSize: 20 })`. A project that used them from a build in between changes those calls the same way.
- **Calls the compiler does not check,** in JavaScript or through `any`, have to be found by a search for the methods.

**Every method of a REST client returns a result.** Up to 1.0.0-beta.2 a method whose only response arm was one success (no declared error, and none that SignWeave derives, such as the 401 of `[Authorize]`) returned its body, and threw an `ApiError` for an error status. It now returns a result like every other REST method, and does not throw for a status. This concerns calls whose parameters stay, too, but not the hub clients:

- **Wrap such a call in `ok()`** to keep what it did: `await orders.get(id)` becomes `await ok(orders.get(id))` ([The value or an error](responses.md#the-value-or-an-error)).
- **A success status the action does not declare** makes `ok()` throw, where the method returned the body before: a 201 from `CreatedAtAction()` in an `ActionResult<T>` action, for example. Declare that status in the backend. The warning `SW2024` names the actions where SignWeave can see it ([A success status the operation does not declare](../reference/responses.md#a-success-status-the-operation-does-not-declare)).
- **The compiler finds the calls whose value you use as the body.** It does not find one whose value you do not use: `await orders.delete(id)` compiles and no longer reports an error. Search for the calls of the client without `ok(`.
- **A `catch` that read `e.body`** of the `ApiError` reads `e.response.body`.
- **The .NET client** has the same change, with `EnsureSuccess()` in place of `ok()` ([Calls that compile but act differently](../reference/responses.md#calls-that-compile-but-act-differently)).

All incompatible changes are listed under BREAKING in the [changelog](https://github.com/SignWeave/signweave/blob/main/CHANGELOG.md).

## See also

- [Filters](../reference/configuration.md#filters-include-and-exclude) and [Leaving out single controllers and hubs](../reference/configuration.md#leaving-out-single-controllers-and-hubs).
- [Stale files](../reference/generated-output.md#stale-files-and-signweave-manifestjson): what a run deletes, and what it overwrites.
