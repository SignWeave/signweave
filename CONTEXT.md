# SignWeave

SignWeave reads an ASP.NET backend's C# source and generates typed clients for several languages from one intermediate model. This glossary fixes the words used for the concepts that model describes.

`docs/glossary.md` repeats the terms that readers of the documentation meet, for the `docs/` folder on its own; a test keeps each of its definitions equal to the one here, so change a definition in both places.

## Language

### Configuration

**Target**:
A named entry in `signweave.yaml` that describes one generated client: its adapter, its filters and its target options.
_Avoid_: output, profile

**Adapter**:
The generator for one client language or framework (`typescript`, `vue`, `react`, `dotnet`). Each adapter declares which target options it understands.
_Avoid_: generator (when meaning the per-language unit), plugin

**Target option**:
An adapter-specific setting on a target, such as the .NET client's root namespace.
_Avoid_: adapter setting, flag

### Routes

**Route placeholder**:
A `{…}` part of a route template that takes its value from the request path.
_Avoid_: route token (those are `[controller]`, `[action]` and `[area]`), route variable

**Catch-all placeholder**:
A route placeholder that takes the rest of the path, slashes included.
_Avoid_: catch-all on its own (there is also the catch-all arm), wildcard

**Path parameter**:
An operation parameter whose value fills a route placeholder.
_Avoid_: route parameter, URL parameter

**Path value**:
What a caller passes for a path parameter, before it is encoded.
_Avoid_: route value (that is what the server reads after routing and decoding)

**Dot segment**:
A path segment that is exactly `.` or `..`. A URL parser resolves it instead of sending it.
_Avoid_: relative segment, traversal

### Queries

**Query object**:
An operation parameter that is an object the action binds from the query: one with `[FromQuery]` or, on a controller without `[ApiController]`, one that names no source (on `POST`, `PUT` and `PATCH` the members of such an object are sent as form fields instead, unless a `[FromBody]` parameter stands next to it). It is one parameter of the client method and is sent member by member.
_Avoid_: complex query parameter, query DTO, filter object (that is one use of it)

**Query member**:
One member of a query object that a client sends: a value, a collection of values, or a nested object with members of its own.
_Avoid_: query field, sub-parameter

**Query key**:
The name a value has in the query, as model binding reads it. For a query member it is the property name or its explicit binder name, behind the keys of the objects around it. It is not the wire name.
_Avoid_: query name, parameter name (that is the name in the method's signature)

**Key prefix**:
The name in front of every key of a query object (`filter.Page`): the parameter's name, or its explicit binder name. A query object has it only where model binding would read the query wrongly without it.
_Avoid_: model name, namespace

**Params object**:
The one object a generated TypeScript method takes for its plain query values and its header parameters, typed `<Controller><Action>Params`: a member per value, with the name of the action's parameter. Route values, the body or form, and a query object are parameters of their own.
_Avoid_: options (that is the request options), query object (that is the backend's), filter

### Operations

**Query**:
An operation that only reads, so a client may send it again by itself and keep and share its result. `GET`, `HEAD` and `OPTIONS` are queries unless `[ClientMutation]` or `operations` in `signweave.yaml` say otherwise, except an action whose only answers on success are navigation results.
_Avoid_: read, safe operation; "query" for the query string of a URL (say query string or query value there)

**Mutation**:
An operation that changes something, so a client sends it only when the caller asks, once. Every HTTP method other than `GET`, `HEAD` and `OPTIONS` is a mutation, and so is an action for one of those whose only answers on success are navigation results, unless `[ClientQuery]` or `operations` say otherwise.
_Avoid_: command, write, unsafe operation

**Classification**:
Whether an operation is a query or a mutation, and what decided it: the HTTP method, an action that only navigates, an attribute on the action, or a pattern of `operations`.
_Avoid_: operation type, verb kind

**Cache key**:
The key under which TanStack Query keeps the result of one query: `[root, controller, action, parameters]`, from `keys` in the generated `queries.ts` (`tanstackQuery: true`). Its start `[root, controller]` matches every query of a controller.
_Avoid_: query key (that is a name in the query string), TanStack key

**Query factory**:
A function in `queries.ts` that takes the parameters of a query's client method and returns TanStack's query options for it: the cache key and a query function that calls the client.
_Avoid_: query hook (it calls no hook), query builder

**Variables object**:
The one object a generated mutation function takes: a member per parameter of the client method, and one per value of its params object, typed `<Controller><Action>Variables`.
_Avoid_: payload, arguments, mutation input

### Responses

**Response arm**:
One status-keyed variant of an operation's typed result: a status code together with the body that may accompany it.
_Avoid_: case, variant, branch

**Handler arm**:
A response arm the action declares itself, through its return type or its response annotations.
_Avoid_: explicit arm, declared response

**Derived arm**:
A response arm that SignWeave adds from endpoint metadata, for a response the action never returns itself (e.g. a 401 from an authentication requirement, or the 400 of `[ApiController]`'s model validation).
_Avoid_: injected arm, middleware arm, synthetic arm

**Global arm**:
An error arm (4xx, 5xx) whose status and body are declared once for the whole API, in the backend or in `responses.global` of `signweave.yaml`, not per action. Every operation has it, with two exceptions: a global 401 or 403 adds no arm and only gives its body to the derived arm, and an entry with `scope: answered` counts only for the operations that answer its status already.
_Avoid_: default arm, common arm, shared error

**Catch-all arm**:
The arm that receives every status the operation does not declare, with its body left untyped.
_Avoid_: default arm, fallback arm

**Result**:
What a generated REST method returns: the union of its operation's response arms and the catch-all arm. In the TypeScript family every method returns one; each arm is one of the runtime's `ApiResponse…` types or `UnexpectedResponse`. In .NET it is a record derived from `ApiResult`, which says the status, the headers and the problem of any result.
_Avoid_: response object, envelope

**Success body**:
The body of a response arm that the operation declares with a 2xx status, as `ok()` hands it out; `undefined` for such an arm without a body. The catch-all arm has none, whatever its status.
_Avoid_: data, payload

**Untyped success**:
The success arm of an action that says neither its success status nor its body (`IActionResult`, `IResult`, warning `SW2006`). In the TypeScript family it takes every 2xx status (`SuccessStatus`), with the status that arrived and the body as `unknown`.
_Avoid_: placeholder arm (in user-facing text), wildcard arm

**Navigation result**:
A result that sends the caller elsewhere or changes its sign-in instead of answering the request: a redirect, a challenge, a sign-in or a sign-out (`SW2028`). Its response is decided at run time, by the redirect or by the authentication scheme, and a client that follows redirects gets what the target answers.
_Avoid_: redirect result (for all four), auth result

**`ApiError`**:
The error the TypeScript runtime's `ok()` and `expectStatus()` throw for an arm the caller does not take. It carries the status, the headers, the operation and that arm as `response`. A generated method never throws it itself.
_Avoid_: HTTP error, failed response

**Problem of an error**:
What an `ApiError` (`problem`) and an `ApiException` (`Problem`) say the server answered with, whatever operation failed: the body, where it is a problem of RFC 9457, as the client's own type `ApiProblem`. Its member `errors` gives the validation errors, the messages per field. Not the generated `ProblemDetails`, which is a type of the backend and the body of an arm that declares it.
_Avoid_: error details, problem details (the backend's type)

**Handled response**:
A response that a hook (`onUnauthorized` or `onResponse` resolving to `handled`, the string `"handled"`) or an HTTP adapter of one's own marked with `markHandled`: something has dealt with it already, so the caller need not show it. The client copies the mark into the arm as `handled: true`; `isHandled` says it for an arm, an `ApiError` and a response. Nothing else changes: the caller gets its arm, and `ok()` still throws.
_Avoid_: suppressed response, silent error

**Optional body**:
A response arm's body that may be absent on the wire, because one of the results merged into the arm has none. It is independent of whether the body may be `null`.
_Avoid_: nullable body

**Nullable body**:
A success arm's body that may be `null`, because the action's return type says so. On the wire the server writes such a `null` as a 204, as an empty body or as the JSON `null`.
_Avoid_: optional body, empty response

### Requests

**HTTP adapter**:
The object a TypeScript client sends every request through (`HttpAdapter`): it gets the method, path, query, headers and body, and returns the response. Not the adapter of a target.
_Avoid_: transport, HTTP client (that is the generated client), fetch wrapper

**Shipped adapter**:
The HTTP adapter SignWeave generates (`createHttpAdapter`), built on `fetch`. A project can use its own instead.
_Avoid_: default adapter, built-in client

**Header parameter**:
An operation parameter the action reads from a request header (`[FromHeader]`). It is a parameter of the .NET client method and a member of the params object in TypeScript, and the client sends its value as that header.
_Avoid_: header argument, custom header (that is one use of it)

**Request options**:
What a caller says about one call of a generated REST method, as its last parameter: today the signal that aborts it.
_Avoid_: call settings, request config

**File response**:
What a client returns for a binary response arm: the file's name, content type and size from the headers, and the body, which is read once and only when the caller asks.
_Avoid_: download, blob (a `Blob` is one way to read it)

**Operation URL**:
The URL a call of an operation would request, without sending anything: `url` on the operation's member in the TypeScript family, the `<Action>Url` method in .NET. It uses the same encoding and checks as the call, and the client's base address. A streaming operation has only this.
_Avoid_: link, endpoint address, href

**Entry point**:
The one object an application creates a backend's clients from: `create<Backend>Client(options)` of the TypeScript family, with the REST clients on one HTTP adapter and the shared hub connections, and the .NET façade `<Backend>Client`. Vue and React provide it to the components.
_Avoid_: root client, unified client, façade (for the TypeScript one; that is the .NET name)

### Hubs

**Shared hub connection**:
The one connection per hub that the TypeScript entry point creates and every consumer uses (`SharedHub`): started, stopped and restarted explicitly, not by a component that comes or goes.
_Avoid_: singleton connection, global hub

**Streaming hub method**:
A hub method whose result, or one of whose parameters, is a stream of items instead of one value.
_Avoid_: stream method, streaming invocation (that is the call, not the method)

### Types

**Well-known type**:
A framework type with a fixed wire contract that a generated client provides wherever its API uses it, independent of include/exclude rules (e.g. `ProblemDetails`).
_Avoid_: built-in type, framework type (framework types in general are not emitted)

**Direction**:
How a type is used, seen from the client: sent (the client sends it, the server reads it) or received (the server writes it, the client receives it). A type has the directions of every position that reaches it.
_Avoid_: input/output (when meaning the direction), inbound/outbound

**Request shape**:
What a type has where it is sent: the fields the server reads, each optional where a payload does not need its key.
_Avoid_: input shape, write model

**Response shape**:
What a type has where it is received: the fields the server writes, each optional only where the server may leave its key out: because of an ignore condition, or because the framework may write a problem without the member (for example `SW2029`, `SW2037`).
_Avoid_: output shape, read model

**Input type**:
The second type the TypeScript family emits for a type that is used in both directions and whose two shapes differ. It has the request shape and the type's name with the suffix `Input`; the type's own name has the response shape.
_Avoid_: request type (a type that is only sent keeps its name), DTO

**Ignore condition**:
The serializer's rule for leaving a property out of the JSON it writes: never, when the value is `null`, or when it is `null` or its value type's default. It comes from the serializer's options or from the property itself, and makes a field optional in the response shape.
_Avoid_: null handling, skip nulls

**Wire name**:
The name a property or an enum member has in the JSON the server writes. It is the C# name unless a naming policy or an explicit name on the member changes it.
_Avoid_: JSON name, serialized name

**Surface**:
The serializer a type crosses the wire with: the controllers' (REST, `AddJsonOptions`) or the hubs' (`AddJsonProtocol`). Each has options of its own; a type has the surfaces of the positions that reach it.
_Avoid_: channel, transport (that is SignalR's), protocol (the hub protocol is one surface's format)

**Naming policy**:
The rule the backend's serializer uses to turn a C# name into a wire name (as written, camelCase, snake_case, …). Properties and enum members each have their own.
_Avoid_: naming convention (when meaning the backend's rule), casing

### Authorization

**Authentication requirement**:
An operation's demand that the caller be authenticated. Failing it yields 401.
_Avoid_: login requirement

**Authorization requirement**:
A demand beyond being authenticated: a policy, a role set, or a custom authorize attribute. Failing it yields 403.
_Avoid_: permission, capability (an application's own kinds of requirement)

**Effective authorization**:
The combined authentication and authorization requirements that apply to one operation, gathered from the action, its controller, the controller's base classes and the app-wide settings (`RequireAuthorization` on the controllers, a global `AuthorizeFilter`, and the fallback policy, which counts only where neither an attribute nor `RequireAuthorization` applies), where anonymous access overrides everything.
_Avoid_: auth level

**Anonymous operation**:
An operation whose effective authorization requires nothing, which is exactly when no 401 arm is derived for it. A 401 it answers itself (a wrong password) is its own, not an ended session.
_Avoid_: public endpoint, unauthenticated call
