# ADR 0040: Every TypeScript method returns a result, and the runtime takes it apart

Date: 2026-12-02
Status: Accepted

Revises ADR 0013 (a method with one response returned its body), ADR 0020 (the arms were written inline) and ADR 0038, addendum (the rule of when a method returns its body). Builds on ADR 0027 and ADR 0037. Applies to the TypeScript family (`typescript`, `vue`, `react`); the .NET client is #297.

## Context

A generated method had two forms (#292):

- **One success form and no other arm:** it returned the body (`Promise<Order>`) and threw `ApiError(status, body: string)` for a status that was not 2xx.
- **Everything else:** it returned a result, the union of its arms and the catch-all arm, and threw for no status.

So a caller had two ways a call could fail, with two shapes: an `ApiError` with the text, or an arm with its typed body. Code that only wanted "the data, or an exception" repeated the same check at every call site. And a backend that added an arm to an operation (a 404, a global error type, a 401 from `[Authorize]`) changed the method from the first form to the second, which broke every call site that used the body.

## Decision

### 1. One rule for all methods

**Every generated REST method returns a result.** No method throws because of a status. A method with exactly one declared response returns `Promise<ApiResponse<200, Order> | UnexpectedResponse>` and reads the response in the same `switch` as every other method. Any other status, including another 2xx, is the catch-all arm. The one exception is an action that says nothing about its success (see 7).

What still throws: a network failure and an abort (what the adapter throws), a refusal before the request (an empty path value, an empty collection a query needs, ADR 0030), and a success body that breaks its declared shape (a missing body, a JSON `null` where none is allowed).

### 2. The arms have names

The arms are no longer written inline. Each is an object type alias of `runtime/http-adapter.ts`, with the same members as the inline type had. So code that reads `r.status`, `r.body`, `r.kind` and `r.unexpected`, arm values built by hand, and a result passed where an index signature is expected, keep compiling:

| Type | Members | For |
|---|---|---|
| `ApiResponse<S, B>` | `status: S; body: B; unexpected?: false` | a body that is always there |
| `ApiResponseOptionalBody<S, B>` | `status: S; body?: B; unexpected?: false` | an error arm (ADR 0027), an optional body, a body of no declared type (`B` is `unknown`) |
| `ApiResponseNoBody<S>` | `status: S; unexpected?: false` | an arm without a body |
| `ApiResponseWithKind<S, K, B>` | `status: S; kind: K; body: B; unexpected?: false` | one form of a status with several bodies (ADR 0038) |
| `ApiResponseWithoutKind<S>` | `status: S; kind?: undefined; body?: undefined; unexpected?: false` | such a status, answered without a body |
| `ApiResponseNullWithoutKind<S>` | `status: S; kind?: undefined; body: null; unexpected?: false` | such a success status, answered with null |
| `UnexpectedResponse` | `status: number; body: string; json?: unknown; unexpected: true` | the catch-all arm (ADR 0020) |

A file is `ApiResponse<200, FileResponse>`. `DeclaredResponse` is any declared arm, `AnyApiResponse` any arm. A schema type with one of these names is imported into `rest-client.ts` under an alias (`ApiResponse as $ApiResponse`), as a type named like a global is (#243).

**Why one object type alias per shape.** We measured three designs with `tsc` 6.0.3 under the repository's settings (`strict`, `exactOptionalPropertyTypes`), with the compiler's errors and the language service's hovers:

- **One alias with conditional types** (`ApiResponse<S, B = never, K = never>`, which picks the shape) narrows like the inline types. But TypeScript shows a conditional alias resolved: errors and hovers show the expanded object (`Property 'body' does not exist on type '{ status: 204; unexpected?: false; }'`), as with inline types.
- **One interface per shape** keeps its name in errors and hovers. But an interface has no implicit index signature. Code that passed a result where `Record<string, unknown>` or `{ [k: string]: unknown }` is expected compiled against the inline types and fails against interfaces (`Index signature for type 'string' is missing in type 'UnexpectedResponse'`).
- **One object type alias per shape** (`type ApiResponse<S extends number, B> = { status: S; body: B; unexpected?: false }`) keeps its name as well: `Property 'body' does not exist on type 'ApiResponseNoBody<204>'`, a method's hover `Promise<ApiResponse<200, Item> | ApiResponseOptionalBody<404, ProblemDetails> | UnexpectedResponse>`, an `expectStatus` result `ApiResponse<200, Item> | ApiResponseOptionalBody<404, ProblemDetails>`. And an object type alias fits an index signature, as the inline types did. We found no place where it loses its name.
- Narrowing on `r.unexpected`, `r.status` and `r.kind` works the same in all three designs and with the inline types.

### 3. One error type

```ts
export interface ApiError<TResponse extends AnyApiResponse = AnyApiResponse> extends Error {
    readonly status: number;
    readonly response: TResponse;
}
```

`response` is the arm that arrived: a declared one, with its `kind` and typed body, or the catch-all arm with the text (`response.body`) and the JSON (`response.json`). The old `body: string` is gone. `new ApiError(response)` is public; the message is `HTTP <status>`, the name `"ApiError"`. It is a class with plain fields, so it compiles under `erasableSyntaxOnly`.

`ApiError` is declared as an interface and a constant whose value is the class. A plain generic class would make `error instanceof ApiError` narrow to `ApiError<any>`, so `error.response` would be `any`. With the constant's `prototype` typed as `ApiError` it narrows to `ApiError<AnyApiResponse>`.

`instanceof ApiError` looks for a mark, `Symbol.for("SignWeave.ApiError")`, which the constructor sets as a member that is not enumerable (`Symbol.hasInstance`). An application with two generated clients has two copies of the runtime, and so two classes. Without the mark, an error of one copy would not be an `ApiError` for the other, and a central error handler would miss it. A class derived from `ApiError` keeps the usual test of its prototype chain. `structuredClone` and `postMessage` give a plain `Error` (without `status` and `response`), and an unhandled rejection prints the response with its body.

To say which operation's arms an error holds, a caller writes `ApiError<ResponseOf<typeof client.rest.items.get>>`, or uses the guard `isErrorOf<typeof client.rest.items.get>(error)`. The guard checks that the error is an `ApiError`; it cannot check which call threw it, so it belongs where one call can have thrown.

### 4. `ok(call)`

```ts
const item = await ok(client.rest.items.get(id)); // Item
```

It takes the promise a generated method returns and resolves to the success body, or throws an `ApiError`. Success is a **declared** arm with a 2xx status. With several success arms it returns the union of their bodies; an arm without a body gives `undefined`. The catch-all arm is always thrown, also with a 2xx status: nothing says what such a body is. The type comes from the result (`SuccessBody<R>`), with no type argument at the call site, for every shape: kinds, an optional body, 204, a file, an unknown body. `queryFn: () => ok(client.rest.items.list())` works as it is.

### 5. `expectStatus(call, ...statuses)`

```ts
const r = await expectStatus(client.rest.items.get(id), 200, 404);
if (r.status === 404) …  // ApiResponseOptionalBody<404, ProblemDetails>
```

It resolves to the declared arms with one of the named statuses and throws an `ApiError` for every other arm, the catch-all arm always. At least one status has to be named: without one, `expectStatus` would always throw. A status the operation does not declare is a compile error at the call site: `Argument of type '500' is not assignable to parameter of type '200 | 404'`. For an action that says nothing about its success (see 7), every 2xx status can be named. Only the named ones get through: `expectStatus(call, 200, 404)` throws for a 204. The arm it resolves to keeps `SuccessStatus` as its status, also when only `204` is named.

The name is `expectStatus`, not `expectStatus`, because Vitest, Jest and Playwright have an `expectStatus` of their own: a test file that imports both would get a duplicate identifier, and where the framework's `expectStatus` is a global, the import would hide it without a word. The name is set in one place of the generator (`RuntimeNames.ExpectStatus`).

### 6. Where they are

`ok`, `expectStatus`, `isErrorOf`, `ApiError`, the arm types, `SuccessStatus` and `ResponseOf` are exported by `runtime/http-adapter.ts` and by the entry point of each target, where the backend has REST: `client.ts` (ADR 0037), `composables/use<Root>Client.ts` and `hooks/use<Root>Client.ts`. The types the helpers are typed with (`DeclaredResponse`, `AnyApiResponse`, `DeclaredStatus`, `SuccessBody`) stay in the runtime. A caller's module does not need them in its declarations (`declaration: true`): a call resolves them, and the declarations name the arm types through the entry point (`import("./generated/client").ApiResponse<200, Item>`). The Vue and React wrappers hand out the clients as before, so they need no change for the new shapes.

### 7. Any 2xx is the success of an action that says nothing about it

Some actions say neither their success status nor their body: `IActionResult`, `ActionResult`, `IResult`, and result classes whose status only the action's code knows (`ObjectResult`, `JsonResult`, `ContentResult`, `StatusCodeResult`). No annotation declares a success either. These get warning `SW2006`. The extractor gives them a placeholder arm with status 200 (ADR 0019).

**Rule: every 2xx status is that arm.** The arm keeps the status that arrived, and its body is read by its content type, as before (#267): JSON as the parsed value, `text/*` as a string, anything else as a `FileResponse`, no body as `undefined`.

**Why:** for such an action nothing says 200. A 204 from `NoContent()` is as likely as a 200 from `Ok(x)`. If the client took only 200, it would claim something it does not know, and `ok()` would throw for an ordinary 204. The client claims nothing it does not know: the status is "some 2xx", and the body is `unknown`.

What stays strict:

- **A typed action.** When the return type or an annotation declares the success (`ActionResult<T>`, `Results<…>`, `[ProducesResponseType(204)]`, `[Produces(typeof(T))]`), only the declared statuses are the success. Another 2xx is the catch-all arm.
- **A result class that says its status** (`OkObjectResult`: 200, `CreatedResult`: 201, `AcceptedResult`: 202). Only that status is the success.
- **An error status nobody declares**, also on an untyped action. It is the catch-all arm.
- **The .NET client.** It still expects 200 (#297).

**Warning `SW2024` (#298).** A typed action whose own `return` statements answer a 2xx it does not declare gets `SW2024` at generation, since the catch-all arm takes that status and `ok()` throws for it. Under an API convention (`[ApiConventionMethod]`, `[ApiConventionType]`) the warning is reported too, with a text of its own. The convention may declare the status for OpenAPI, but SignWeave does not read conventions (#307), so the generated client lacks it all the same. Staying silent there would let a call that worked before 1.0 start throwing without a word. ASP.NET Core applies a convention only to an `[ApiController]` (`ApiBehaviorApplicationModelProvider`), only to an action without response metadata of its own (`ApiResponseTypeProvider.GetApiResponseTypes`), and only where the action's name matches a convention method or `[ApiConventionMethod]` names one. Response metadata is `[ProducesResponseType]`, `[Produces]` with a type, `[ProducesDefaultResponseType]` or any other attribute that implements `IApiResponseMetadataProvider`, on the action, a method it overrides, its controller or a base class; one such attribute replaces the convention completely. The convention text comes only where the first two hold; otherwise the normal text comes. SignWeave does not match names (that belongs to #307), so the convention text can come for an action no convention method matches, or for a status the convention does not declare; the remedy is the same and does no harm. Response metadata added as a global filter is not seen. Because an annotation on the action replaces the convention, the action has to declare all its statuses there, not only the missing one.

The IR marks the arm with `RestResponse.TakesAnySuccessStatus`. Its `StatusCode` stays 200, so the .NET client and the model's other readers see what they saw before.

**The type.** The arm is `ApiResponseOptionalBody<SuccessStatus, unknown>`, or `ApiResponseNoBody<SuccessStatus>` for a `StatusCodeResult`, which never writes a body. `SuccessStatus` is the union of the numbers 200 to 299. We measured it against `status: number` with `tsc` 6.0.3, on a result with the arm, a declared `ApiResponseOptionalBody<404, ProblemDetails>`, a `ApiResponseNoBody<401>` and `UnexpectedResponse`:

- **With `status: number`,** `r.status === 404` does not narrow, also after `!r.unexpected`. The 404 branch keeps the success arm too, so `r.body` is `unknown` instead of `ProblemDetails | undefined`. `expectStatus(call, 500)` compiles, because 500 is a `number`.
- **With `SuccessStatus`,** once `!r.unexpected` has ruled out the catch-all arm (whose `status` is a `number`), `r.status === 404` narrows to the 404 arm, and the last `else` to the success arm with `status: SuccessStatus`. `if (r.unexpected) … else r.body` narrows as before. Hovers and errors keep the names: `ApiResponseOptionalBody<SuccessStatus, unknown> | ApiResponseOptionalBody<404, ProblemDetails>`, and `Argument of type '500' is not assignable to parameter of type 'SuccessStatus | 401 | 404'`.

`ok()` resolves to `unknown` for it, and gives `undefined` for an empty 204. `expectStatus()` takes any 2xx and the declared statuses (see 5). Its result type is `ArmsOfStatus<R, S>`: the declared arms whose status overlaps the named ones. That is the same as `Extract<R, { status: S }>` for arms with one status, and it keeps the success arm when a 2xx is named. The generated method reads the arm in the `default` branch of its `switch`, behind `isSuccessStatus(response.status)`, a type guard of the runtime. The declared statuses keep their `case`.

## Consequences

- **A new arm no longer breaks a call site that uses `ok()`.** The body's type stays the same while the backend adds an error arm or a global one. Only a new success form changes it.
- **One error shape.** Whatever a call threw for a status is an `ApiError` with the arm that arrived.
- **Breaking:** every method that returned its body returns a result. `await x()` becomes `await ok(x())`. `catch (e) { e.body }` becomes `e.response` (`e.response.body` is the text where `e.response.unexpected`, the typed body otherwise). A success status that a typed action does not declare is no longer a success: an action declared `Ok<T>` that answers 201, or an `ActionResult<T>` that answers `Accepted()`, arrives in the catch-all arm, and `ok()` throws for it. An untyped action still succeeds with any 2xx (see 7).
- `ApiError` is no longer a reserved TypeScript type name: no generated client imports it.
- **Cost:** checking the generated output of the two sample backends takes about 8 % more types and 14 % more instantiations; the check time stayed within the noise of the runs (0.3 s against 0.36 s).
- **Not covered:** the .NET client (#297).

## Rejected

- **One generic alias for every shape:** its errors and hovers are those of the inline types (see 2).
- **One interface per shape:** it breaks code that passes a result where an index signature is expected (see 2).
- **Keeping a body-returning form for one success arm:** two rules, two error shapes, and a call site that breaks when an arm is added.
- **Letting `ok()` accept a 2xx that a typed operation does not declare:** its body has no type, so the caller would get a value the types lie about. An untyped action has no such type to lie about: its body is `unknown` anyway (see 7).
- **`status: number` for the success of an untyped action:** a check of a declared error status no longer narrows (see 7).
- **Only 200 for the success of an untyped action:** nothing says 200, and an ordinary `NoContent()` would throw in `ok()`.
- **A plain generic class `ApiError<T>`:** `instanceof` gives `ApiError<any>`.
