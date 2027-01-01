[Documentation](README.md) › Glossary

# Glossary

A selection of the words these pages use with a fixed meaning. The project's glossary is [`CONTEXT.md`](https://github.com/SignWeave/signweave/blob/main/CONTEXT.md) in the source repository: it has every term, the words to avoid and the terms only contributors need. Each definition on this page is the one there, word for word; a test checks it.

## Configuration

**Target**:
A named entry in `signweave.yaml` that describes one generated client: its adapter, its filters and its target options.

**Adapter**:
The generator for one client language or framework (`typescript`, `vue`, `react`, `dotnet`). Each adapter declares which target options it understands.

**Target option**:
An adapter-specific setting on a target, such as the .NET client's root namespace.

## Routes and queries

**Route placeholder**:
A `{…}` part of a route template that takes its value from the request path.

**Path parameter**:
An operation parameter whose value fills a route placeholder.

**Path value**:
What a caller passes for a path parameter, before it is encoded.

**Query object**:
An operation parameter that is an object the action binds from the query: one with `[FromQuery]` or, on a controller without `[ApiController]`, one that names no source (on `POST`, `PUT` and `PATCH` the members of such an object are sent as form fields instead, unless a `[FromBody]` parameter stands next to it). It is one parameter of the client method and is sent member by member.

**Query member**:
One member of a query object that a client sends: a value, a collection of values, or a nested object with members of its own.

**Params object**:
The one object a generated TypeScript method takes for its plain query values and its header parameters, typed `<Controller><Action>Params`: a member per value, with the name of the action's parameter. Route values, the body or form, and a query object are parameters of their own.

## Operations

**Query**:
An operation that only reads, so a client may send it again by itself and keep and share its result. `GET`, `HEAD` and `OPTIONS` are queries unless `[ClientMutation]` or `operations` in `signweave.yaml` say otherwise, except an action whose only answers on success are navigation results.

**Mutation**:
An operation that changes something, so a client sends it only when the caller asks, once. Every HTTP method other than `GET`, `HEAD` and `OPTIONS` is a mutation, and so is an action for one of those whose only answers on success are navigation results, unless `[ClientQuery]` or `operations` say otherwise.

**Cache key**:
The key under which TanStack Query keeps the result of one query: `[root, controller, action, parameters]`, from `keys` in the generated `queries.ts` (`tanstackQuery: true`). Its start `[root, controller]` matches every query of a controller.

## Responses

**Response arm**:
One status-keyed variant of an operation's typed result: a status code together with the body that may accompany it.

**Handler arm**:
A response arm the action declares itself, through its return type or its response annotations.

**Derived arm**:
A response arm that SignWeave adds from endpoint metadata, for a response the action never returns itself (e.g. a 401 from an authentication requirement, or the 400 of `[ApiController]`'s model validation).

**Global arm**:
An error arm (4xx, 5xx) whose status and body are declared once for the whole API, in the backend or in `responses.global` of `signweave.yaml`, not per action. Every operation has it, with two exceptions: a global 401 or 403 adds no arm and only gives its body to the derived arm, and an entry with `scope: answered` counts only for the operations that answer its status already.

**Catch-all arm**:
The arm that receives every status the operation does not declare, with its body left untyped.

**Handled response**:
A response that a hook (`onUnauthorized` or `onResponse` resolving to `handled`, the string `"handled"`) or an HTTP adapter of one's own marked with `markHandled`: something has dealt with it already, so the caller need not show it. The client copies the mark into the arm as `handled: true`; `isHandled` says it for an arm, an `ApiError` and a response. Nothing else changes: the caller gets its arm, and `ok()` still throws.

**Optional body**:
A response arm's body that may be absent on the wire, because one of the results merged into the arm has none. It is independent of whether the body may be `null`.

**Nullable body**:
A success arm's body that may be `null`, because the action's return type says so. On the wire the server writes such a `null` as a 204, as an empty body or as the JSON `null`.

**Navigation result**:
A result that sends the caller elsewhere or changes its sign-in instead of answering the request: a redirect, a challenge, a sign-in or a sign-out (`SW2028`). Its response is decided at run time, by the redirect or by the authentication scheme, and a client that follows redirects gets what the target answers.

## Requests and clients

**HTTP adapter**:
The object a TypeScript client sends every request through (`HttpAdapter`): it gets the method, path, query, headers and body, and returns the response. Not the adapter of a target.

**Shipped adapter**:
The HTTP adapter SignWeave generates (`createHttpAdapter`), built on `fetch`. A project can use its own instead.

**Header parameter**:
An operation parameter the action reads from a request header (`[FromHeader]`). It is a parameter of the .NET client method and a member of the params object in TypeScript, and the client sends its value as that header.

**Request options**:
What a caller says about one call of a generated REST method, as its last parameter: today the signal that aborts it.

**File response**:
What a client returns for a binary response arm: the file's name, content type and size from the headers, and the body, which is read once and only when the caller asks.

**Entry point**:
The one object an application creates a backend's clients from: `create<Backend>Client(options)` of the TypeScript family, with the REST clients on one HTTP adapter and the shared hub connections, and the .NET façade `<Backend>Client`. Vue and React provide it to the components.

**Shared hub connection**:
The one connection per hub that the TypeScript entry point creates and every consumer uses (`SharedHub`): started, stopped and restarted explicitly, not by a component that comes or goes.

## Types

**Well-known type**:
A framework type with a fixed wire contract that a generated client provides wherever its API uses it, independent of include/exclude rules (e.g. `ProblemDetails`).

**Request shape**:
What a type has where it is sent: the fields the server reads, each optional where a payload does not need its key.

**Response shape**:
What a type has where it is received: the fields the server writes, each optional only where the server may leave its key out: because of an ignore condition, or because the framework may write a problem without the member (for example `SW2029`, `SW2037`).

**Input type**:
The second type the TypeScript family emits for a type that is used in both directions and whose two shapes differ. It has the request shape and the type's name with the suffix `Input`; the type's own name has the response shape.

**Ignore condition**:
The serializer's rule for leaving a property out of the JSON it writes: never, when the value is `null`, or when it is `null` or its value type's default. It comes from the serializer's options or from the property itself, and makes a field optional in the response shape.

**Wire name**:
The name a property or an enum member has in the JSON the server writes. It is the C# name unless a naming policy or an explicit name on the member changes it.

**Naming policy**:
The rule the backend's serializer uses to turn a C# name into a wire name (as written, camelCase, snake_case, …). Properties and enum members each have their own.

## Authorization

**Authentication requirement**:
An operation's demand that the caller be authenticated. Failing it yields 401.

**Authorization requirement**:
A demand beyond being authenticated: a policy, a role set, or a custom authorize attribute. Failing it yields 403.

**Anonymous operation**:
An operation whose effective authorization requires nothing, which is exactly when no 401 arm is derived for it. A 401 it answers itself (a wrong password) is its own, not an ended session.
