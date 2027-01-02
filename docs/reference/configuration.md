[Documentation](../README.md) › Reference

# Configuration (`signweave.yaml`)

A `signweave.yaml` says which clients are generated from a backend and what belongs to each. It is optional: without one, `signweave generate --target <adapter>` generates everything the backend has. Point the CLI at the file with `--config`, and the MSBuild task with the `Config` metadata ([CLI and MSBuild](cli-and-msbuild.md)).

## Every key

```yaml
targets:                          # the clients to generate
  - name: web                     # required: what --target and `Targets = …` in attributes name
    adapter: vue                  # typescript | vue | react | dotnet; defaults to `name`
    output: ../web/src/api        # default output folder, relative to this file
    include: ["MyCompany.Api.**"] # types that may be generated; empty: all
    exclude: ["MyCompany.Api.Admin.**"]   # types that are left out; wins over include
    renames:                      # new names for this target, by full type name
      MyCompany.Api.Contracts.OrderDto: Order
    options:                      # target options, per adapter
      restWrappers: false

routeOptions:
  lowercaseUrls: true             # mirrors RouteOptions.LowercaseUrls
  suppressAsyncSuffixInActionNames: false   # mirrors MvcOptions.SuppressAsyncSuffixInActionNames

serialization:
  rest:
    propertyNaming: camelCase     # asWritten | camelCase | PascalCase | snake_case | kebab-case | SCREAMING_SNAKE_CASE | SCREAMING-KEBAB-CASE
    enumNaming: camelCase         # the same values; also makes enums strings
    defaultIgnoreCondition: whenWritingNull   # never | whenWritingNull | whenWritingDefault
  signalR:                        # the same three keys, for the hubs' options (AddJsonProtocol)
    propertyNaming: camelCase

responses:
  global:                         # error bodies the backend declares for the whole API
    - type: MyCompany.Api.ErrorInfo
      statuses: [400, 500]
      scope: all                  # all | answered: only operations that answer the status already
  emptyErrorBody: problemDetails  # problemDetails | none
  fallbackAuthorization: authenticated     # none | authenticated | policy
  controllerAuthorization: policy          # none | authenticated | policy
  invalidModelState: validation            # validation | all | none
  problemDetailsOrder: beforeControllers   # beforeControllers | afterControllers: where AddProblemDetails() is registered
  problemDiscriminator:           # the member that tells the framework's plain problem from a validation problem
    property: $type
    problem: problem
    validation: [validation]

operations:                       # queries and mutations where the HTTP method says otherwise; every target
  queries:
    - MyCompany.Api.ItemsController.Search
  mutations:
    - MyCompany.Api.InvitationsController.Accept
```

| Key | What it does | Details |
|---|---|---|
| `targets[].name`, `adapter`, `output` | One generated client: its name, its adapter and where it goes. | [Targets](#targets-name-adapter-output) |
| `targets[].include`, `exclude` | Which types, controllers and hubs the target has. | [Filters](#filters-include-and-exclude) |
| `targets[].renames` | New names of types, controllers and hubs for the target, the counterpart to `[ClientRename]`. | [Renames](#renames-in-the-config-renames) |
| `targets[].options` | Settings of the target's adapter. | [Target options](#target-options-options) |
| `routeOptions.lowercaseUrls` | Lower-case paths, as the backend generates them. Read from the backend's source where it sets `RouteOptions.LowercaseUrls` to a constant without a doubt; the key replaces what is read. | [Routes](routes-and-url-values.md#lower-case-paths-routeoptionslowercaseurls) |
| `routeOptions.suppressAsyncSuffixInActionNames` | Whether the `[action]` route token is the method's name without a trailing `Async`. Read from the backend's source where it sets `MvcOptions.SuppressAsyncSuffixInActionNames` for certain, and `true` otherwise, as in ASP.NET Core; the key replaces what is read. | [Route tokens](routes-and-url-values.md#route-tokens) |
| `serialization.rest.*` | Pins the REST serializer's naming policies and ignore condition where detection cannot see them. | [Serialization](serialization.md#forcing-the-rest-json-options-escape-hatch) |
| `serialization.signalR.*` | The same for the hubs' serializer (`AddJsonProtocol`). | [Serialization](serialization.md#hubs-addjsonprotocol) |
| `responses.global` | Global arms: a body type and the error statuses it is written for. | [Responses](responses.md#one-error-body-for-the-whole-api) |
| `responses.global[].scope` | Which operations get the entry's arms: `all` (the default) or `answered`, only those that have an arm for the status without `responses.global`. | [Responses](responses.md#only-where-the-status-is-answered-scope) |
| `responses.emptyErrorBody` | Whether status code pages fill an empty error with `ProblemDetails`. | [Responses](responses.md#empty-errors-filled-by-status-code-pages) |
| `responses.fallbackAuthorization`, `controllerAuthorization` | What app-wide authorization requires, for the 401 and 403 arms and whether an operation is anonymous; `controllerAuthorization` covers `MapControllers().RequireAuthorization(…)` and a global `AuthorizeFilter`. | [Responses](responses.md#authorization-without-an-attribute) |
| `responses.invalidModelState` | Which operations of an `[ApiController]` get the 400 arm of automatic model validation: `validation` (those whose request is validated, the default), `all` or `none`. | [Responses](responses.md#400-from-model-validation) |
| `responses.problemDetailsOrder` | Where the backend registers `AddProblemDetails()`: `beforeControllers` (before `AddControllers()` and its siblings) or `afterControllers`. Read from the source where it is certain; the key replaces what is read, and is believed, also where the source shows no `AddProblemDetails()` (one in a package or a referenced project): a wrong `beforeControllers` makes the client require members of a `ProblemDetails` subclass that the server leaves out. | [Responses](responses.md#the-order-of-addproblemdetails-and-addcontrollers) |
| `responses.problemDiscriminator` | A member the backend writes into the framework's problems (`property`), its value in a plain `ProblemDetails` (`problem`) and in a validation problem (`validation`, a list): splits an arm that has both, which nothing else tells apart (`SW2038`). | [Responses](responses.md#a-plain-problem-or-a-validation-problem) |
| `operations.queries`, `operations.mutations` | Which actions are queries and which are mutations where their HTTP method says otherwise, for every target. | [Queries and mutations](#queries-and-mutations-operations) |

- **Keys are case-sensitive camelCase.** An unknown key is warning `SW5001`, with a suggestion for a near miss; it has no effect.
- **A key in `serialization.rest`, `serialization.signalR`, `responses` or `routeOptions` replaces what SignWeave detects** in the backend's source for that setting. Leave it out to keep the detection. Where `responses.problemDetailsOrder` says the opposite of an order the source shows with certainty, the key is applied and warning `SW5008` says so.
- **Two keys are read and ignored** (warning `SW5002`): `sourceProject` and `targets[].extends`. Delete them.
- **An invalid value fails the run:** a target without a `name`, a duplicate name, an adapter that does not exist, an unknown value of a `serialization` or `responses` key (`responses.global[].scope` included, also a list or a mapping there), a `responses.global` entry without a `type` or without `statuses`, a status there that is no HTTP status (100 to 599) or that is listed twice across all entries, a `routeOptions` value that is no boolean, a `responses.problemDiscriminator` without a `property`, a `problem` or a `validation` value, with an empty value, or with a value listed twice or as both `problem` and `validation`, a wrong target option, a `renames` entry that is a pattern or has no name, an `operations` list that is no list of patterns, an empty pattern, a pattern in both `queries` and `mutations`.
- **Renames** are `[ClientRename]` in the source or a target's `renames` ([what a rename renames](#what-clientrename-renames), [renames in the config](#renames-in-the-config-renames)).

## Targets: `name`, `adapter`, `output`

Each entry under `targets:` is one generated client with its own surface ([ADR 0022](../adr/0022-config-consumers-and-key-validation.md)). The ADR and some of the CLI's messages call it a consumer.

- `name` identifies the target.
- `adapter` is the generator that builds it: `typescript`, `vue`, `react` or `dotnet`. It defaults to `name`. A name that isn't an adapter id needs `adapter:`, and a target named after an adapter must use that adapter.
- `output` is its default output folder, relative to the `signweave.yaml`.

Several targets can share an adapter:

```yaml
targets:
  - name: web
    adapter: vue
    output: ../web/src/api
    exclude: ["MyCompany.Api.Admin.**"]
  - name: admin
    adapter: vue
    output: ../admin/src/api
  - name: dotnet            # named after its adapter, so 'adapter' can be left out
    output: ../MyCompany.Client
```

- `signweave generate --project … --config signweave.yaml` without `--target` generates every target into its `output` and loads the backend once. The warnings of all targets are checked together, so a failing `--warnings-as-errors` writes nothing. With several targets each one needs an `output` of its own, and `--out` is rejected.
- `--target admin` generates only that target. `--out` overrides its `output`.
- `--target vue` without a target named `vue` in the config generates with the `vue` adapter and without the filters, renames, options and `output` of any target. The top-level keys (`routeOptions`, `serialization`, `responses`, `operations`) still apply.
- MSBuild: `GeneratorTarget` names the target. Without `OutputDir` metadata, its `output` applies.

## Filters: `include` and `exclude`

By default everything the backend's controllers and hubs use is generated. Three things change that, in this order ([ADR 0004](../adr/0004-filter-precedence.md)):

1. `[ClientInclude]` and `[ClientExclude]` on a type, a controller or a hub win, and so does `[ClientExclude]` on an action, a hub method or a method of a hub's receiver interface. Where both attributes apply, `[ClientExclude]` wins.
2. The target's `include` and `exclude` lists apply to what no attribute decides.
3. Otherwise a type is generated when something generated references it.

```yaml
targets:
  - name: typescript
    exclude:
      - "MyCompany.Internal.**"
```

- **A pattern is matched against the full name of a type** (namespace and name). `*` stands for one part of the name between dots, `**` for any number of parts. So `MyCompany.Api.**` matches `MyCompany.Api` and everything below it, and not `MyCompany.ApiInternal.Report`. Next to other text `**` is any text, over dots as well: `MyCompany.Api**` also matches `MyCompany.ApiInternal.Report`.
- **`exclude` wins over `include`.** An empty `include` list allows everything.
- **`[ClientInclude]` on an action or a hub method does not bring it back** when its controller or hub is excluded. Put it on the controller or hub, and `[ClientExclude]` on the methods you do not want.
- **To see what a broad pattern lets in,** run `signweave inspect --summary`: it lists the controllers of each target with their number of operations ([CLI](cli-and-msbuild.md#how-much-does-a-client-have-inspect---summary)).
- **`[ClientInclude]`, `[ClientExclude]` and `[ClientRename]`** come from the `SignWeave.Attributes` package, which the backend references. Each takes an optional `Targets` list.
- **`SignWeave.Attributes` may be older than the tool.** The attributes are read by their full name (`SignWeave.ClientExcludeAttribute`), whatever version of the package declares them. A difference between the two versions alone is no fault, so no warning compares them. Only an attribute that a later version added needs that version of the package.

In those attributes, a `Targets` string matches one target by its name, or every target of an adapter by the adapter id:

- `Targets = new[] { "admin" }` applies only to `admin`.
- `Targets = new[] { "vue" }` applies to `web` and `admin` above.

For renames, the most specific wins: a rename for the target beats a rename for its adapter, which beats an untargeted one. Matching is case-sensitive. A string that matches nothing (`"Admin"`, `"TypeScript"`) is warning `SW5003`.

### What `[ClientRename]` renames

The attribute gives a name in the generated client. It never changes what is on the wire: the route, the method name SignalR uses and the JSON property name stay what the server reads and writes.

| On | It names | In the clients |
|---|---|---|
| a controller, a hub | the client | `[ClientRename("Articles")]` on `ItemsController` gives `ArticlesClient` and `createArticlesClient`. |
| a record, a class, a struct, an enum | the generated type, and its `Input` type in TypeScript | `Article`, `ArticleInput`. |
| an action | the client method | `[ClientRename("FetchItem")]` on `Get` gives `fetchItem(…)` in TypeScript and `FetchItemAsync(…)` in .NET. The request is the same. A renamed action is taken out of the [naming of overloads](routes-and-url-values.md#overloaded-actions). |
| a hub method | the client method | `fetchCount()` invokes the hub's `GetCount`. |
| a method of a hub's receiver interface | the subscription | `onItemArrived(…)` in TypeScript and `OnItemArrived(…)` in .NET listen to `Pushed`. |
| a property of a type | the member, **in .NET only** | The record has the property under the new name with a `[JsonPropertyName]` that says the wire name: `[property: JsonPropertyName("title")] string DisplayLabel`. A property that overrides or hides one of a base record has the name the base gives it. |
| a property of a form's DTO | the member of the form's record, **in .NET only** | `new UploadsSendForm(Caption: …)`; the form key stays `title`. |

- **The name is used as you write it,** with what the target does to every method name: TypeScript lowers the first letter, .NET appends `Async` unless the name ends with it already (`Fetch` and `FetchAsync` both give `FetchAsync`). Give each target its own form with `Targets` where one spelling does not fit both.
- **A property is not renamed in TypeScript, Vue and React.** A TypeScript type is the JSON the client parses and writes, in REST bodies and in hub payloads, so a member's name is its wire name; another name would need a mapping of every payload in both directions. A rename that applies to such a target is warning `SW4004`. Scope it to the .NET targets (`Targets = new[] { "dotnet" }`) to say that this is what you want, or change the wire name itself with `[JsonPropertyName]`.
- **A new name has to be an identifier:** a letter or `_`, then letters, digits and `_`, and no keyword of the target's language. `[ClientRename("fetch-item")]` or `[ClientRename("class")]` is not applied, on whatever it stands, and warning `SW4005` says why.
- **A rename onto a name that is taken is an error,** like two types of one name ([Name collisions](#name-collisions)): two operations of a controller's client (also with a name the [naming of overloads](routes-and-url-values.md#overloaded-actions) gives), two members of a hub's client, two members of a record (its base's members count), two members of a form. Generation stops and names both. In TypeScript `List` and `list` are one method, because the first letter is lowered.
- **In a hub payload a property is renamed only where both serializers agree on its wire name.** A renamed member says its wire name explicitly. When `AddJsonOptions` and the hub's JSON protocol name it differently (`first_name` and `firstName`), that one name would be wrong in a hub payload, so the rename is not applied on a type a hub sends or receives, with warning `SW4004`. A member with a `[JsonPropertyName]` has one name everywhere and is renamed.
- **Anywhere else the attribute has no effect, and warning `SW4005` says so:** on an interface, on a method that is no action, no hub method a client can invoke and no method of a receiver interface, and on a property that is no member of a generated type (a property of a controller, a static or ignored one). `[ClientInclude]` and `[ClientExclude]` on a property are reported the same way: a type has its members on every target; `[JsonIgnore]` keeps one off the wire. Three places are not reported: `[ClientInclude]` and `[ClientExclude]` have no effect on a hub's receiver interface itself, or on a method that is no action, no hub method and no method of a receiver interface, and none of the attributes has an effect on a property of an interface. To leave events out, put `[ClientExclude]` on the methods of the receiver interface.
- **An overridden action or hub method:** `[ClientRename]` and `[ClientExclude]` are read on the method a controller or a hub serves, its last override, and are not inherited. On a `virtual` or `abstract` method they reach a controller that inherits it, and not one that overrides it: the override keeps its name and its inclusion unless it has the attribute itself. Warning `SW4005` names such an override (#271).
- **A type nothing references is not generated,** and an attribute on it or on its properties is unused, not reported.

### Renames in the config: `renames`

A target's `renames` gives a type, a controller or a hub a new name for that target, without touching the backend's source: for a type you cannot or do not want to annotate, or a name one client team wants for its code ([ADR 0004, addendum](../adr/0004-filter-precedence.md#addendum-renames-in-the-config-85)).

```yaml
targets:
  - name: typescript
    renames:
      MyCompany.Orders.ItemDto: OrderItem          # a type
      MyCompany.Legacy.Contracts.Item: LegacyItem  # one side of a name collision
      MyCompany.Api.Outer.Inner: InnerCode         # a nested type; Outer+Inner works too
      MyCompany.Api.Page: Paged                    # Page<T>: every Page<X> is Paged<X>; "Page<T>" works too
      MyCompany.Api.ItemsController: Articles      # a controller: ArticlesClient, createArticlesClient
  - name: dotnet                                   # keeps the source names
```

- **A key is the full name of one type**, as the `include` and `exclude` patterns name it: the namespace, the containing types and the name, without type parameters. A pattern (`*`) is refused when the file is loaded, as are a key without a name and two keys for the same type.
- **It renames what a type-level `[ClientRename]` renames:** the generated type (in TypeScript its `Input` type too), or the client of a controller or a hub. Members (an action, a hub method, a property) are renamed with the attribute only: a property's name is its wire name in TypeScript ([above](#what-clientrename-renames)).
- **`[ClientRename]` wins.** Where an attribute renames the type for the target, the entry has no effect, and warning `SW5002` names the entry and the attribute.
- **The name goes through the checks the attribute's does:** a name that is no identifier, or a keyword of the target's language, is not applied (warning `SW5002`), and a name that another type, controller or hub has is a [name collision](#name-collisions).
- **An entry that names no type of the backend renames nothing:** warning `SW5004`, with the nearest name. An entry for a type of the backend that the target's client does not have (excluded, or referenced by nothing) is not reported, as an attribute on such a type is not.
- **Per target only.** Each target has its own `renames`; a type keeps its name for the targets that do not list it.

### Leaving out single controllers and hubs

A pattern is matched against the full name of a type, so it can name one controller or hub as well as a namespace:

```yaml
targets:
  - name: typescript
    exclude:
      - "MyCompany.Api.OrdersController"    # this controller gets no client
      - "MyCompany.Api.Legacy.**"           # nor does anything in this namespace
```

This is the way to move to a generated client step by step: exclude the controllers a hand-written client still covers, and take them off the list one at a time.

- **Prefer `exclude` for this.** `include` applies to DTOs as well: a list that names only controllers leaves their DTOs out, and the client then types them as `unknown` (warning `SW4002`). An `include` list has to cover the DTO namespaces too.
- **The DTOs of an excluded controller go with it** when nothing else in the client uses them. A type is generated when something that is generated for the target references it: an operation, a hub method, or another generated type. The same holds for the types of a single action or hub method under `[ClientExclude]`.
- **To keep such a type**, for example for a hand-written client that still uses it, put `[ClientInclude]` on it (for every target, or for the targets it names). An entry of the target's `include` list that is the type's full name, without a wildcard, does the same from the config (`"MyCompany.Api.Contracts.OrderDto"`; for a generic type the name without its type parameters). A target without other `include` entries needs `"**"` next to it, because the list leaves out everything it does not name. The entry does not keep a type that an `exclude` pattern matches, such as one in `MyCompany.Api.Legacy` above: `exclude` wins, and only `[ClientInclude]` keeps that type. A type that is included explicitly in one of these two ways is generated whether or not something references it, as long as some action or hub method of the backend uses it.
- **An `include` pattern with a wildcard keeps nothing by itself.** It says which types may be generated, not that they are wanted: a type `"MyCompany.**"` covers still goes when nothing generated references it.
- `[ClientExclude]` on the controller does the same from the source, for every target, or for the targets it names.

## Queries and mutations: `operations`

Every operation of the model is a **query** (it only reads) or a **mutation** (it changes something) ([ADR 0039](../adr/0039-queries-and-mutations.md)). Outputs that treat the two differently, such as a client-side cache that sends a query again by itself and keeps its result, read it from there. `queries.ts` of the `vue` and `react` targets with `tanstackQuery: true` does: a query gets query options with its query key there, a mutation mutation options with its mutation key, so a `POST` classified as a query is one there ([Use TanStack Query](../guides/tanstack-query.md)). The other files of those targets, the `typescript` target and the .NET client call every operation the same way.

- **The HTTP method is the default.** The safe methods `GET`, `HEAD` and `OPTIONS` are queries; `POST`, `PUT`, `PATCH`, `DELETE` and any other method are mutations. One exception: a safe method's action whose only answer on success is a redirect, a challenge, a sign-in or a sign-out is a mutation by default, because a client must not send it again by itself (`SW2028`, [Navigation results](responses.md#navigation-results)); a `queries` pattern or `[ClientQuery]` makes it a query, and a `mutations` pattern or `[ClientMutation]` on it is no repetition (no `SW5005`, `SW5006`, `SW2034`) but keeps it a mutation whatever is annotated later. An action with several HTTP methods is one operation, for its first route (warning `SW2014`), and that route's method counts.
- **`[ClientQuery]` on an action makes it a query** whatever its method: a search with a body in a `POST`, a preview, a calculation. **`[ClientMutation]` makes it a mutation**: a `GET` with a side effect, such as a link that accepts an invitation.
- **`operations` in `signweave.yaml` does the same without touching the source.** It is top-level and applies to every target.
- **The attribute wins over `operations`,** which wins over the method.

<!-- illustration: backend actions classified by attribute -->
```csharp
[HttpPost("search"), ClientQuery]
public ActionResult<IReadOnlyList<Item>> Search(ItemSearch search) => …;

[HttpGet("{id}/accept"), ClientMutation]
public IActionResult Accept(Guid id) => …;
```

```yaml
operations:
  queries:
    - MyCompany.Api.ItemsController.Search          # every overload of Search
    - MyCompany.Api.ReportsController.Preview*      # PreviewTotals, PreviewLines, …
    - MyCompany.Api.Calculations.**                  # every action below the namespace
  mutations:
    - MyCompany.Api.InvitationsController.Accept
```

- **A pattern names an action:** the full name of its controller (namespace, containing types and name, as `include` and `exclude` name a type), a `.`, and the action's C# method name. That is the name in the source: not the route, not a `[ClientRename]` name, and with an `Async` suffix where the method has one (`SearchAsync`), whatever `suppressAsyncSuffixInActionNames` says.
- **The globs are those of `include` and `exclude`.** `*` stands for one part between dots, or for the rest of a part (`Preview*`); `**` for any number of parts. So `MyCompany.Api.ReportsController.*` is every action of that controller and `MyCompany.Api.**` every action of every controller below the namespace. `MyCompany.Api.*` matches no action: it names a type, and `*` never crosses a dot (write `MyCompany.Api.*.*` for the actions of the controllers directly in the namespace).
- **A pattern matches every overload** of the method.
- **An action of a base class is named by the controller it is served under:** `MyCompany.Api.ItemsController.List` for a `List` that `ItemsController` has from `ListingController`. A pattern that names an abstract base class matches nothing: it serves no action itself.
- **Both attributes on one action fail the generation**, and so does an action that a pattern of `queries` and a pattern of `mutations` both match; the error names the action and both patterns. The same pattern in both lists fails when the file is loaded.

What is reported ([Diagnostics](../diagnostics.md)):

| What | Code |
|---|---|
| An attribute that says what the method says already (`[ClientQuery]` on a `GET`, `[ClientMutation]` on a `POST`). | warning `SW2034` |
| A query on `PUT`, `PATCH` or `DELETE`, by the attribute or a `queries` pattern: it is obeyed. A client may send a query again by itself, which such a method rarely allows. Reported per action, also for a pattern with a wildcard. | warning `SW2035` |
| A pattern without a wildcard that says what the method says already for the action it matches. | warning `SW5005` |
| A pattern that says what the method says already for some of its matches (a pattern with a wildcard, or one whose overloads have different methods), once per pattern with the count. Listing a whole controller is normal. | info `SW5006` |
| A pattern that matches no action, with the nearest name; a method that is no operation (`SW2015`, `SW2031`) does not count, and the message names it. | warning `SW5007` |
| A pattern that an attribute overrules for some action, or whose every action has an attribute that says the same already. | warning `SW5002` |
| A pattern listed twice in one list. | warning `SW5002` |
| `[ClientQuery]` or `[ClientMutation]` on a method that is no operation: a hub method (hub methods are not classified), an action without a route through attribute routing and an HTTP method, or a method an override replaces (the attributes are not inherited, as `[ClientExclude]` and `[ClientRename]` are not; put them on the override). Where another controller serves the overridden action itself, the warning names the override the attribute does not reach. | warning `SW4005` |

An info is printed and never fails a run, with `--warnings-as-errors` or a baseline alike. `signweave inspect --explain <action>` says how each action is classified and why ([CLI](cli-and-msbuild.md)).

## Name collisions

Generated types use the simple C# name (no namespace), and clients use the controller or hub class name. Two types from different namespaces can therefore end up with the same name, for example `A.Contracts.Item` and `B.Contracts.Item`. The same goes for two controllers or hubs with the same class name. SignWeave never renames anything on its own. Generation fails instead, with one error that lists every collision for the target:

```
Type name collision for target 'typescript': 'A.Contracts.Item' and 'B.Contracts.Item' would both be emitted as 'Item'. Rename one of them with [ClientRename("…")] (optionally scoped with Targets = …), or an entry in the target's renames in signweave.yaml.
```

To fix it, rename one side, either for every target or only for the targets that clash:

<!-- illustration: attribute syntax -->
```csharp
[ClientRename("LegacyItem")]                                   // all targets
[ClientRename("LegacyItem", Targets = new[] { "typescript" })] // only the typescript target
```

or, without touching the source, in the target's [`renames`](#renames-in-the-config-renames): `B.Contracts.Item: LegacyItem`. Two actions or hub methods of one name are renamed with the attribute only.

The check runs per target after filters and renames, over the types that are generated for that target. So these are never reported:

- an excluded type;
- a type that nothing generated references: one that only an excluded controller or hub, an action or hub method under `[ClientExclude]`, a hub method that returns a stream, or a parameter that is no parameter of the client method uses (a server-only one, a header parameter that is left out with `SW2050`). This holds with an `include` list as well.

A type that is included explicitly (`[ClientInclude]`, or an `include` entry that is its full name) is generated although nothing references it, and so it takes part. Some rules differ by target:

- TypeScript (`typescript`, `vue`, `react`) can't overload by generic arity, so `Page` and `Page<T>` collide. The `dotnet` target allows both.
- Names that the generator imports next to your types are reserved:
  - TypeScript: `HttpAdapter` and `RequestOptions` for types used in REST signatures (plus `Blob`, `FileResponse` and `FormData` once the client has files or forms), and `HubConnection` and `Unsubscribe` for types used in hub signatures.
  - `dotnet`: `DateOnly` and `TimeOnly`, `FileResponse` and `FileUpload` for types used in REST signatures once the client has files or forms, and the `Microsoft.AspNetCore.SignalR.Client` type names for types used in hub signatures.
- TypeScript refuses some names for a type, so a type that would be emitted under one is an error of the same kind ("which is a word TypeScript reserves"): a reserved word, also of strict mode (`class`, `enum`, `switch`, `let`, `await`), a built-in type (`string`, `object`, `number`, `any`, `unknown`, `never`, `boolean`, `bigint`, `symbol`, `undefined`), and a type operator, which cannot name a type where one stands (`readonly`, `keyof`, `unique`, `infer`); for an integer enum, which is a `const` as well, `eval` and `arguments`; for an enum or a polymorphic union, which are type aliases, `as`. Rename the type for the TypeScript targets (`[ClientRename("Choice", Targets = new[] { "typescript" })]`, or `"Class"` for `class`: a type's new name is checked as it is written, not with its first letter lowered as a method's); the `dotnet` target writes such a name with its `@`. A type named like a global that `rest-client.ts` and `hub-client.ts` use themselves (`Promise`, `String`, `JSON`, `Error`, `Map`, `ReadonlyMap`, `Object`, `Record`, `Omit`, and `FormData` and `Blob` as long as the client has no files or forms) is no error: those files import it under an alias (`import type { Promise as $Promise }`), and `schema.ts` keeps its name. The same holds for a type named like a type of the response arms in the runtime (`ApiResponse`, `ApiResponseOptionalBody`, `ApiResponseNoBody`, `ApiResponseWithKind`, `ApiResponseWithoutKind`, `ApiResponseNullWithoutKind`, `UnexpectedResponse`, `SuccessStatus`): `rest-client.ts` imports it as `$ApiResponse`. `ApiError` is no reserved name: no generated client imports it. `TypeNameMatrixTests` holds both rules to tsc for every keyword and those globals. A type parameter is the type's own and is renamed instead: one TypeScript refuses gets one more trailing underscore (`Page<in_>`). One that no member of the interface uses gets a `_` in front (`Marker<_T>`), so `tsc` with `noUnusedParameters` does not report it (TS6133, #301). Parameters, properties and enum members are covered under [the names of a client](#names-a-client-cannot-write-as-they-are). (#243)

### Names a client cannot write as they are

What a client declares itself is named by the client, never sent, so a name TypeScript reserves gets a stable replacement there; what is on the wire keeps the backend's name.

- **Parameters** of REST methods and hub methods: a reserved word, `arguments` and `eval`, and a name the generated method uses itself get a trailing underscore (`default_`, `class_`). Arguments are passed by position; the query key, the form key and the hub argument are unchanged. In a REST method this concerns route values and query objects only.
- **Query and header values** of REST methods keep their names, reserved words included: they are members of the method's [params object](typescript-client.md#the-parameters-of-a-method) (`{ default: 1 }`). The keys and the Variables types of `queries.ts` have the same names.
- **The type of a params object,** `<Controller><Action>Params`, keeps its name next to a type of the backend that has the same one: `rest-client.ts` and `queries.ts` import that one under an alias (`$OrdersListParams`), and `schema.ts` keeps its name. Of two params types that come out with one name, the second gets a trailing underscore. Neither is an error.
- **Type parameters:** one more trailing underscore where the name without its trailing underscores is one TypeScript refuses (`in` is `in_`, `in_` is `in__`).
- **Methods of REST and hub clients, and the members of the entry point** keep their names, reserved words included (`delete`, `class`): a member of an object may have them. Where TypeScript would read a name otherwise, the client writes it so that it stays a member, and a caller calls it by its name: an action or a hub method `New` is the quoted `"new"(…)` in the client's interface (`new(…)` would be a construct signature), still called as `client.new()`; a controller called `__proto__` is a computed key of `rest` (`__proto__: value` would set the object's prototype). A hub method whose name is the subscription of one of the hub's events (`OnGot` next to the event `Got`, whose subscription is `onGot`) gets a trailing underscore (`onGot_`); SignalR still calls it by its own name. `MethodNameMatrixTests` holds these names to tsc for every keyword and the names an object has from its prototype, as an action, a hub method, an event, a controller and a hub. (#270)
- **A name the generated client has itself keeps its meaning; the backend's member gets a trailing underscore** (#287). What is sent and invoked is unchanged, and no warning is raised.
  - TypeScript: an action or a hub method `Then` is `then_`: a `then` method would make the client object a thenable, which `await` calls, so an `async` function that returns the client never resolves.
  - .NET, a hub client: a hub method whose client name is one of the lifecycle's (`StartAsync`, `StopAsync`, `RestartAsync`, `DisposeAsync`, from `Start`, `Stop`, `Restart`, `Dispose`) or `EnsureStartedAsync`, `State`, `ConnectionId`, is that name with `_` (`StartAsync_`); an event `Closed`, `Reconnecting` or `Reconnected` is `OnClosed_`, where `OnClosed` would have been an overload of the connection's own event, and a lambda could bind to either.
  - .NET, the façade: a controller or a hub named like a member of `object` (`ToString`, `Equals`, `GetHashCode`, `GetType`), or a hub named `DisposeAsync`, is that name with `_` in `Rest` and `Hubs`. The .NET name matrix (`MethodNameCompileTests`) holds every such name to the C# compiler, with no member hiding another.
- **Properties and enum members** keep their names: in TypeScript they are keys of an object type and of the `const` of an integer enum, where a reserved word is allowed (`item.class`, `Status.default`).
- **Type names** are not replaced, see above. In `dotnet` every one of these names is written with its `@` ([The .NET client](dotnet-client.md)).

## Target options (`options:`)

Each target can carry options of its adapter. The `dotnet`, `vue` and `react` adapters have some; `typescript` has none.

### `dotnet`

```yaml
targets:
  - name: dotnet
    options:
      rootNamespace: MyCompany.Client # namespace + csproj/assembly name
      clientName: MyCompany           # MyCompanyClient, AddMyCompanyClient(), ...
      packageVersions:                # versions of the generated csproj's packages
        Microsoft.AspNetCore.SignalR.Client: 8.0.11
```

| Option | Default | Effect |
|---|---|---|
| `rootNamespace` | `<BackendName>.Client` | Root namespace of the generated client; also names the generated `*.csproj` and therefore the assembly/package. Must be dot-separated C# identifiers that are not keywords. The default takes the project's name as it is where that is a C# namespace. Otherwise a `_` stands for every character a namespace cannot have, and in front of a part that begins with a digit, is a keyword or is empty: a project `my-shop` gives `my_shop.Client` (#319). |
| `clientName` | `<BackendName>` without its dots and the other characters a C# identifier cannot have (`My.Shop` gives `MyShop`) | Prefix for the façade (`<Name>Client`, `I<Name>Client`), its options (`<Name>ClientOptions`) and the DI extension (`Add<Name>Client`). Must be a single C# identifier. Where `<Name>Client` or `I<Name>Client` is already the name of a controller's or a hub's client, or of its interface, `Api` is added to the prefix until it is not (`ShopApiClient`, #313). This holds for a configured name too. Only the .NET client uses this option; the TypeScript entry point is always named after the project. |
| `packageVersions` | the generator's floating versions, `8.0.*`, or `9.0.*` for `System.Text.Json` and `Microsoft.Bcl.AsyncInterfaces` when the client needs `[JsonStringEnumMemberName]` for the names of an enum ([What the project needs](dotnet-client.md#what-the-project-needs)) | A mapping of a package the generated project references to the `Version` it gets: `Microsoft.AspNetCore.SignalR.Client`, `Microsoft.Extensions.Options`, `Microsoft.Extensions.DependencyInjection.Abstractions`, `System.Text.Json`, `Microsoft.Bcl.AsyncInterfaces` (in any case). A version (`8.0.11`), a floating version (`8.0.*`) or a range (`"[8.0.11]"`, `"[8.0.1, 9.0)"`; quote it in YAML). A package that is not listed keeps the generator's version. |
| `centralPackageManagement` | `false` | `true`: the generated project names no versions and sets `ManagePackageVersionsCentrally` to `true`, so the versions are the `PackageVersion` items of the `Directory.Packages.props` of the repository it is generated into; that file needs one for each package above. Cannot be combined with `packageVersions`. |

With MSBuild, the `RootNamespace`/`ClientName` metadata on the `SignWeaveBackend` item wins
over these options, because it lives in the consuming project while `signweave.yaml` is shared
by every project that generates from it.

### `vue` and `react`

```yaml
targets:
  - name: vue          # or react
    options:
      restWrappers: false   # no composables/use<Resource>Client.ts (react: hooks/use<Resource>Client.ts)
      tanstackQuery: true   # queries.ts with the TanStack Query building blocks
```

| Adapter | Option | Default | Effect |
|---|---|---|---|
| `vue` | `restWrappers` | `true` | `false` leaves the REST composables (`composables/use<Resource>Client.ts`) out. The hub composables (`composables/use<Hub>Hub.ts`) and the entry point's file (`composables/use<Backend>Client.ts`) are generated either way. |
| `react` | `restWrappers` | `true` | `false` leaves the REST hooks (`hooks/use<Resource>Client.ts`) out. The hub hooks (`hooks/use<Hub>Hub.ts`) and the entry point's file (`hooks/use<Backend>Client.ts`) are generated either way. |
| `vue`, `react` | `tanstackQuery` | `false` | `true` adds `queries.ts` with cache keys, query options and mutation options for TanStack Query, and exports it from `client.ts`. Needs `@tanstack/vue-query` or `@tanstack/react-query` 5.100.11 or later. Without REST controllers nothing is added. See [Use TanStack Query](../guides/tanstack-query.md). |

With `SignWeave.Build` the options are set in the `signweave.yaml` that the `Config` metadata names; there is no item metadata for it.

A REST wrapper only holds `create<Resource>Client(adapter)` for a component. A project that
creates its clients elsewhere, in stores for example, calls `create<Resource>Client` from
`rest-client.ts` itself and has no use for one file per controller. Nothing else in the
output changes, and nothing in it imports the wrappers. The next run deletes the wrapper
files an earlier run wrote (see [Stale files](generated-output.md#stale-files-and-signweave-manifestjson)). For a backend without
hubs the output is then that of the `typescript` adapter and the entry point's file.

### Validation

Options are validated when the config loads: an unknown key, an empty value, a value that is a list or a
mapping, an invalid name, a `restWrappers`, `tanstackQuery` or `centralPackageManagement` that is not `true` or `false`, a `packageVersions` that is no mapping, names a package the project does not reference or gives no version, `packageVersions` together with `centralPackageManagement: true`, or options on a
target whose adapter takes none (`typescript`) fail generation with an error.
