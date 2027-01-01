# ADR 0040: Every TypeScript method returns a result, and the runtime takes it apart

Date: 2026-12-02
Status: Accepted

Revises ADR 0013 (a method with one response returned its body), ADR 0020 (the arms were written inline) and ADR 0038, addendum (the rule of when a method returns its body). Builds on ADR 0027 and ADR 0037. Applies to the TypeScript family (`typescript`, `vue`, `react`); the .NET client follows in the addendum (#297).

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

The name is `expectStatus`, not `expect`, because Vitest, Jest and Playwright have an `expect` of their own: a test file that imports both would get a duplicate identifier, and where the framework's `expect` is a global, the import would hide it without a word. The name is set in one place of the generator (`RuntimeNames.ExpectStatus`).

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
- **The .NET client.** It still expected 200 here; since the addendum (#297) it takes any 2xx as well.

**Warning `SW2024` (#298).** A typed action whose own `return` statements answer a 2xx it does not declare gets `SW2024` at generation, since the catch-all arm takes that status and `ok()` throws for it. Under an API convention (`[ApiConventionMethod]`, `[ApiConventionType]`) the warning is reported too, with a text of its own. The convention may declare the status for OpenAPI, but SignWeave does not read conventions (#307), so the generated client lacks it all the same. Staying silent there would let a call that worked before 1.0 start throwing without a word. ASP.NET Core applies a convention only to an `[ApiController]` (`ApiBehaviorApplicationModelProvider`), only to an action without response metadata of its own (`ApiResponseTypeProvider.GetApiResponseTypes`), and only where the action's name matches a convention method or `[ApiConventionMethod]` names one. Response metadata is `[ProducesResponseType]`, `[Produces]` with a type, `[ProducesDefaultResponseType]` or any other attribute that implements `IApiResponseMetadataProvider`, on the action, a method it overrides, its controller or a base class; one such attribute replaces the convention completely. The convention text comes only where the first two hold; otherwise the normal text comes. SignWeave does not match names (that belongs to #307), so the convention text can come for an action no convention method matches, or for a status the convention does not declare; the remedy is the same and does no harm. Response metadata added as a global filter is not seen. Because an annotation on the action replaces the convention, the action has to declare all its statuses there, not only the missing one. *(Changed by #307, see [ADR 0019](0019-response-annotations.md), addendum of 2026-12-04: SignWeave reads API conventions and matches action names. For a typed action, the statuses of the convention that applies are arms and count as declared, and `SW2024` names the convention and the statuses it declares. The text that a convention "may" declare the status stays only where SignWeave cannot read the convention. Response metadata added as a global filter is read, and it switches conventions off, as in the framework.)*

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
- **Not covered here:** the .NET client. The addendum below covers it (#297).

## Rejected

- **One generic alias for every shape:** its errors and hovers are those of the inline types (see 2).
- **One interface per shape:** it breaks code that passes a result where an index signature is expected (see 2).
- **Keeping a body-returning form for one success arm:** two rules, two error shapes, and a call site that breaks when an arm is added.
- **Letting `ok()` accept a 2xx that a typed operation does not declare:** its body has no type, so the caller would get a value the types lie about. An untyped action has no such type to lie about: its body is `unknown` anyway (see 7).
- **`status: number` for the success of an untyped action:** a check of a declared error status no longer narrows (see 7).
- **Only 200 for the success of an untyped action:** nothing says 200, and an ordinary `NoContent()` would throw in `ok()`.
- **A plain generic class `ApiError<T>`:** `instanceof` gives `ApiError<any>`.

## Addendum (2026-12-04): the .NET client returns a result too (#297)

The .NET client now follows section 1. Before, a method of an operation with one success form and no other arm returned the value (`Task<Order>`) and threw an `HttpRequestException` for a status that was not 2xx. That had the same problems as in TypeScript: two ways to fail, and a call site that broke when the backend added an arm.

### Decided

1. **Every .NET REST method returns its result record,** also for an operation with one declared response. No generated method throws because of a status.
2. **`ApiException : HttpRequestException`** carries the status (`Status`), the response headers (`Headers`), the raw body (`Body`) and the arm that arrived (`Result`). It has a public constructor. An existing `catch (HttpRequestException)` still catches it. `StatusCode` of the base class is set in the client's `net8.0` and `net10.0` builds. The `netstandard2.0` build has no constructor that takes it, and the property has no setter. An app on .NET 5, 6 or 7 uses that build, so `StatusCode` is `null` there; before, `EnsureSuccessStatusCode()` set it on those runtimes. We did not set it through reflection: that would cost trimming warnings for a value that `Status` already has.
3. **Each result record has `EnsureSuccess()`.** It returns the success value, or throws the `ApiException`. An extension method on `Task<TResult>` makes `await client.Items.GetAsync(id).EnsureSuccess()` work. It uses `ConfigureAwait(false)` and builds without warnings on all three targets.
4. **There is no counterpart of `expectStatus`.** A `switch` on the result does that job in C#.
5. **Each client keeps its own `ApiException`,** in its root namespace: no shared runtime type, no new package dependency. A file that imports two generated clients names the exception by an alias (`using ShopError = Shop.Client.ApiException;`) or by its full name; the bare name is ambiguous there (CS0104). `catch (HttpRequestException)` catches the exceptions of both. A shared base class between `HttpRequestException` and each client's `ApiException` can be added after 1.0 without a break: code that catches either type keeps catching what it caught.
6. **Several success arms with the same body share `EnsureSuccess()`** (option F, [below](#several-success-forms-what-ensuresuccess-returns)).

### Details

Each of these can be changed later.

- **A success without a body:** `EnsureSuccess()` returns `void`, and the task version a plain `Task`. TypeScript's `ok()` gives `undefined` there; `void` is the C# way to say the same.
- **An action that says nothing about its success** (`SW2006`, section 7): every 2xx that the operation does not declare otherwise goes into its success arm, as in TypeScript. The arm stands for 200, but the status that arrived is kept, and `ApiException.Status` shows it. Before, the .NET client expected exactly 200.
- **Files:** a `FileResponse` that is the success is handed out open; the caller disposes it. A file, or an untyped value that may be a file, in an arm that `EnsureSuccess()` throws is disposed before the exception leaves. The exception's `Body` is `null` there, because the client did not read the body as text; the value is in `Result`.
- **Streaming endpoints** (`SW2019`) still get no method, as before.
- **The catch-all arm `Unexpected` is always thrown,** also with a 2xx status, as `ok()` does: nothing says what its body is. A 204 where the value may not be null is `Unexpected` now. Before, it threw a `JsonException`.
- **An error arm without a body reads the response text,** so the exception's `Body` has what the server sent.
- **Status and headers are not public members of the arms.** They are stored inside the record and come out through the exception. So two arms with the same members stay equal, and `ToString()` shows only the members. ~~A public `Status` on every arm can be added later without breaking anything.~~ *Amended on 2026-12-31 (#405): that was not so. A `Status` on the base takes the positional parameter of `Unexpected`, and a backend type of that name can clash with it. Both are solved, and the status, the headers and more are public on every result now ([addendum](#addendum-2026-12-31-the-status-the-headers-and-the-problem-on-every-net-result-405)).*
- **`ToException()` is public on every arm,** so a `switch` can end with `default: throw result.ToException();`.
- **Where the types live:** `ApiResult` (the base of every result), `ApiException` and `ApiResultExtensions` are in the client's root namespace, in `ApiResult.cs`. The generated code refers to them with `global::`. Inside a result record, the backend's types are written with their namespace too (`global::Root.Contracts.Item`), because a nested arm such as `Ok` hides a type of the same name. `ApiResultExtensions` is not in the `.Rest` namespace: there it would hide a type of the backend with that name. What is measured: a backend type named `Ok`, `Created`, `NoContent`, `BadRequest`, `NotFound`, `Conflict`, `Unexpected`, `ApiResult`, `ApiException` or `ApiResultExtensions` compiles, and each arm holds the backend's type when called against a hosted backend.
- **A file belongs to the caller until `EnsureSuccess()` runs.** Every arm that holds a `FileResponse`, the success and the errors alike, keeps the response open. A caller that switches on the arm instead disposes the file itself; an untouched 404 with a file keeps its connection (measured).
- **Reading:** a success body that has to be there is read from the stream, as before. The other arms read the text, which the exception needs.
- **No trace of the old shape:** no method returns its value any more, and no option brings it back. `RestResults.IsResult` in `SignWeave.Core` is now unused; it is left in place to keep this change out of the IR.
- **Hub clients are not part of this.** A hub method's result is not an HTTP response.

### Several success forms: what `EnsureSuccess()` returns

An operation can have several success arms (200 and 201 with different bodies), or one success arm with several forms (ADR 0038). There is no single type for `EnsureSuccess()` to return then.

**Count.** In the two sample backends there are 22 operations (19 in `SampleBackend`, 3 in `SampleAuthBackend`). Each has exactly one success arm, and none has several forms. So none of them is affected today.

**Options:**

| | What `EnsureSuccess()` does | Cost |
|---|---|---|
| A | It does not exist for such a result. The caller uses a `switch`. | The caller writes more code for these operations. Adding any other option later breaks nothing. |
| B | It returns the result itself, after throwing for every arm that is not a success. | The caller still has to take the result apart. The return type differs from every other result. |
| C | It returns `object?`. | No type safety. The caller casts. |
| D | It returns a common base type of the bodies. | Most bodies share no base type except `object`. Needs type analysis in the generator. |
| E | For 200 with a body plus 204 without: it returns `T?`. | Only covers that one case. Hides whether the 204 arrived. |
| F | When all success arms share one body type: it returns that type. | Only covers that case. The status that arrived is lost. |

**Decided: F, on top of A.** A result gets `EnsureSuccess()` when it has exactly one success arm that is not a case of forms, as before. It also gets one when it has several success arms that all carry the same body: the same C# type with the same nullability and optionality, none a case of forms. `EnsureSuccess()` then returns that body, and the `Task<TResult>` extension does the same. Which status arrived is not returned; the XML comment says so and points to a `switch` on the arm. Since #307 this case is common: a convention gives `ActionResult<Item> Post` a 200 and a 201, both with an `Item`.

- **Not the same body, so no `EnsureSuccess()`:** another type (200 `Item`, 201 `Other`), another nullability (200 `Item` next to the optional `Item?` of an untyped 202, #307), a typed body next to none (200 `Item` and 204, a file and 204), an untyped body next to a typed one. The XML comment says why.
- **The untyped body next to none: `object? EnsureSuccess()`** (decided for #321, [ADR 0019](0019-response-annotations.md), addendum of #321). Success arms with the body nobody declares (`object? Value`, read by its content type), all the same, beside arms without a body (204, `typeof(void)`): `[ProducesResponseType(200)]` and `[ProducesResponseType(204)]` on an `IActionResult`. `EnsureSuccess()` and the `Task<TResult>` extension return `object?`: the untyped arm's value, null for an arm without a body. Its XML comment says that a status without a body gives null and that a `switch` on the arm tells the statuses apart. Why: the untyped body is already `object?` and already null for a 200 without content, and (200) with (202) already share one `EnsureSuccess()`; null for the 204 adds no ambiguity that was not there. Before #321 such a result had `void EnsureSuccess()`, since the 200 had no body, so a call that ignored the result keeps compiling. This is not E: E would type the body (`T?`) and hide the 204 behind a null a typed body does not otherwise have, while here the body was untyped and nullable already. Typed bodies are untouched by it: a 200 `Item` and a 204, a file and a 204, an untyped body next to a typed one have no `EnsureSuccess()`, and E stays left for after 1.0.
- **All without a body** (200 and 204): `void EnsureSuccess()`. A single success without a body has `void EnsureSuccess()` too, and nothing is lost, since no arm has a body to return.
- **Files:** the same rules as for one success arm. A file in a success arm is handed out; a file in an arm that is thrown is disposed.

**Left for after 1.0: E, and a union-typed return.** E (`T?` for 200 `T` and 204) hides whether the 204 arrived, and C# has no union type to return the bodies of different arms. Both can be added later without a break: a result that has no `EnsureSuccess()` today can get one, and no caller's code changes meaning. Adding them now would fix a shape before we know which one callers need.

## Addendum (2026-12-10): the headers of the response on every arm (#390)

An arm had `status`, `body`, `kind`, `unexpected` and `handled`, not the headers of its response. Only `onResponse` saw them, and it hands nothing back to the call site. A caller that needs one header of one answer (the `Date` header, to estimate the offset of the server's clock, for a 200 with a body and a 204 alike) had no way to it.

### Decided

- **Every arm the client returns has `headers`:** the declared arms, the catch-all arm, an arm without a body, an arm marked as handled. The generated method returns every arm through `handledArm` (#362), which now sets it, so the change is in `runtime/http-adapter.ts` only; `rest-client.ts` is byte for byte the same.
- **The type is `HttpResponse["headers"]`,** `{ get(name: string): string | null }`: what the adapter contract asks of a response already, and the only thing the runtime reads of it. Not the DOM's `Headers`, which an adapter of one's own would have to build. The value is the response's own object: the `Headers` of `fetch` with the shipped adapter. No new name in the runtime, so no new clash with a type of the backend.
- **Optional in the types** (`headers?:`), on every arm type and on `DeclaredResponse`. Section 2 promises that arm values built by hand keep compiling, and the documentation shows one (`{ status: 200, body: note }`); this repository's own tests build them (`ClientEntryTests` of the TypeScript target). A required member breaks each of them, and every test double that returns a result for a mocked method. Optional costs the caller a `?.`: `r.headers?.get("Date")`.
- **Not enumerable** (`Object.defineProperty`, writable and configurable), as the mark of `ApiError` and of a handled response are. Measured with Node: an arm with an enumerable `Headers` prints as `"headers":{}` in `JSON.stringify`, makes `structuredClone` throw a `DataCloneError` (a result kept in `history.state`, sent to a worker, stored in IndexedDB), and changes the equality of tests that compare an arm with `toEqual` (`samples/frontends/vanilla-ts/e2e/wire.spec.ts`, the printed arms of `ResponseHookRoundTripTests`). Not enumerable, all three stay as they were, and two arms with the same members stay equal, as in the .NET client (addendum of #297: status and headers are not part of an arm's equality). Destructuring and `in` read it; a spread copy leaves it out. What copies or compares by enumerable members does not see it, and that is not only new data: TanStack Query's structural sharing (`replaceEqualDeep`, measured with `@tanstack/query-core` 5.108.4) keeps the earlier object for a refetch with an equal answer, so an arm kept as query data has the headers of the first answer, and copies a changed answer without them (`headers` is `undefined`). The documentation says to read the header in the query function and return the value; `VueQueryPatternsTests` asserts both cases.
- **`ApiError` gets `headers`** as well, a getter that reads `response.headers`. It carries `status` beside `response` already, and the .NET `ApiException` has `Headers`. A getter on the prototype, not a field, so `JSON.stringify` of an error keeps what it had. Optional in the interface, so an error object written by hand needs none.
- **The TanStack wrappers keep handing on the body.** A page that needs a header writes its own query function, calls the client and keeps the generated key, so the cache entry and its data are those of the generated query ([Use TanStack Query](../guides/tanstack-query.md#a-header-of-the-answer)).

### Consequences

- **Not breaking:** no existing code changes meaning or stops compiling. `switch (r.status)`, `ok()`, `expectStatus()`, `isHandled`, destructuring and hand-written arms compile as before (the type checks of the generated output and `ResponseHeadersRoundTripTests` show it); a result prints, serializes and compares as before.
- **An adapter whose response has no `headers` at run time** (plain JavaScript, a cast) breaks the contract already: such an arm gets `headers: undefined`, and the calls whose bodies the client reads by their content type fail as they did.
- **Across origins** a browser shows only the response headers CORS lets through; `get` gives `null` for the others. That is the platform's, and documented.

## Addendum (2026-12-31): the operation on every arm (#406)

An `ApiError` did not say which operation it came from. The request knows it (`HttpOperation`, #266), but the arm did not carry it, and `ok()` and `expectStatus()` see only the arm. Two operations that fail with the same status looked alike in a shared error handler, so applications passed a name of their own along with every call. `onResponse` gets the operation, but it does not help code that catches the error, and only the shipped adapter has it.

### Decided

- **Every arm the client returns has `operation`,** by the pattern of `headers` (addendum of #390): optional in the seven arm types and in `DeclaredResponse`, set by `handledArm`, and not enumerable, for the reasons measured there (equality, `JSON.stringify`, `structuredClone`). `handledArm` takes it as a third parameter; the generated method passes the operation's frozen constant, the object the request had.
- **`ApiError` gets `operation`,** a getter on the prototype that reads `response.operation`, optional in the interface. So `JSON.stringify` of an error and an error written by hand stay as they were.
- **The type is `HttpOperation` as it is:** `controller`, `action`, `anonymous`. The entry points export it now, since an application's error handler names it. It is not in the arm's own members, so no arm type has a type parameter more.
- **The message stays `HTTP <status>`.** Error trackers group by message, and a caller that wants the operation in it has both parts.
- **A network error and an abort carry no operation.** They are what `fetch` or the adapter throws, no `ApiError`; wrapping them would change what a caller catches.
- **.NET is unchanged:** each operation has a result type of its own, so `ApiException.Result` names it (`NotesGetResult.NotFound`).

### Consequences

- **Not breaking.** Hand-written arms and errors compile and give `undefined`; a result prints, serializes and compares as before (`ResponseOperationRoundTripTests`).
- **Every `rest-client.ts` changes** in one place per method: the third argument of `handledArm$`.

## Addendum (2026-12-31): the problem of an error, in both languages (#404)

An application that shows errors in one place needs the title, the detail and the messages per field of a problem, whatever operation failed. An `ApiError` had them in `response.body` or `response.json`, typed per operation or `unknown`; an `ApiException` had the text, to be parsed again, or one record per operation to match. Every application wrote a guard of its own.

### Decided

- **`ApiError.problem` and `validationErrors`, `ApiException.Problem` and `ValidationErrors`.** They are read when they are asked for, from what is held already: the arm in TypeScript (getters on the prototype, optional in the interface, by the pattern of `headers` and `operation`), and in .NET the `JsonElement` of the arm, else the text, else the value of an arm that was built in code. The arms, their types and what is thrown do not change.
- **A type of the client, `ApiProblem`.** The generated `ProblemDetails` is not in every client, and a backend may have a type of that name. In TypeScript it is an object type with an index signature, and `problem` is the body itself, no copy, except for a `status` written as a string (below); in .NET a sealed record whose `Extensions` hold every other member as a `JsonElement`, cloned, so that they outlive the document.
- **One rule for both, by the media type or by the shape.** `application/problem+json` is not enough: a typed result with a `ProblemDetails` arrives as `application/json` (ADR 0038). So any other JSON object is a problem as well if `type`, `title` or `detail` is a string and none of the five members has a wrong type. That can take an error type of the backend's own with a `title` for a problem; its title is what a display would show. The runtime and `ApiResult.cs` implement the rule once each, and the tests of both languages run the same table of answers (`ApiProblemBackends`).
- **The content type is a gate in .NET too.** .NET holds the text of a declared arm whatever its content type, and TypeScript does not read a body that is not JSON. .NET therefore looks at the headers it stored, so that a `text/plain` that looks like JSON gives nothing in either language.
- **With `application/problem+json`, a member of a wrong type does not matter.** RFC 9457 says that a consumer ignores such a member. TypeScript hands out the member as the server sent it; .NET gives `null` for that member, which is not in `Extensions` either.
- **A `status` written as a string is the number it says (#422).** A backend with `NumberHandling = WriteAsString` (ADR 0042) writes `ProblemDetails.status` as `"404"`. First this was a wrong type: with `application/problem+json` .NET had no number and TypeScript a text its type did not name, and a typed result (`application/json`) had no problem at all. Now the text of a 32-bit whole number counts as the number in both languages, always and not only where the model knows that option: the runtime files do not depend on the backend, and an option the extractor does not see does no harm. Only the text the serializer writes counts, so `"0404"`, `"404.0"` and `"open"` are a wrong type as before.
  - **TypeScript makes a copy there,** the one exception from "no copy": the body keeps the text, which its type names (`` `${number}` ``), and `ApiProblem.status` stays a `number`. The copy is kept per body, so `error.problem === error.problem`.
  - **The price** is one more shape that can be taken for a problem: an error type of the backend's own with a `title` and a `status` like `"404"`. With a `status` of `404`, or without one, it was taken for one before.
  - **Not taken:** a type `number | string` (every caller would have to convert), and the rule only for a backend whose options say so.
- **`validationErrors` is the conservative reading of `errors`:** the keys whose value is a list of strings, as the server sent them. A list, a text, or an object without such a key gives `undefined` (`null`), not an empty map, so "there are messages per field" stays a plain check. An empty object is an empty map: the server sent the shape, without a field.
- **A success has no problem.** The rule above says "any JSON object", and a `Note` with a `title` fits it. The arm of a declared 2xx gives `undefined`. A 2xx nobody declares is thrown and may be such a `Note` (a 201 the operation does not declare, `SW2024`), so there only the media type counts.
- **TypeScript reads JSON on an error arm declared without a body.** The 401 and 403 of an authorized operation and a `NotFound()` that status code pages fill are declared without one, and are the errors a central display sees most. .NET has read their text; TypeScript let go of it (ADR 0019, #267). Now `keepProblem` of the runtime reads such a body where the content type is JSON, or missing, and `handledArm` puts it on the arm under a symbol, not enumerable: the type of the arm, `Object.keys`, equality, `JSON.stringify` and a spread copy are as before, and only `ApiError.problem` reads it. Anything else, an event stream included, is let go of as before. Where the body breaks off or the call is aborted after the headers, the arm is there without a problem, as it was. The same way an arm declared as a string keeps JSON that is an object, which .NET holds as text: model validation answers a 400 with a problem also where the action declares a text for it. The price is that such a call waits for the end of a JSON body.
- **An arm built in code has the problem of its value,** so a test double behaves like the server. It has no headers, and is judged by its body alone. In .NET the value is written with the JSON options a client has by default: an arm does not know the client it would have come from.

### Consequences

- **Not breaking:** `ok()`, `expectStatus()` and `EnsureSuccess()` throw for the same arms as before; an `ApiError` prints and serializes as before, and an error written by hand compiles.
- **A new name in the root namespace of the .NET client,** `ApiProblem`, and one more type exported by the TypeScript entry points. A contract of that name keeps working (`ApiResultNameTests`); a .NET file that imports both namespaces writes one of the two with its namespace, as for `ApiException`.

## Addendum (2026-12-31): the status, the headers and the problem on every .NET result (#405)

`ApiResult` kept the status and the headers private. Code that handles the results of several operations alike had to build an exception to read them (`result.ToException().Status`), while the arms of the TypeScript targets have both.

### Decided

- **`Status`, `Headers`, `IsSuccess`, `Problem` and `ValidationErrors` are public on `ApiResult`.** They have the names and the meaning they have on `ApiException`.
- **`IsSuccess` says what `EnsureSuccess()` does.** It is true for a declared arm with a 2xx status, and false for `Unexpected`, also with a 2xx. The base learns it from its constructor, which every result record calls once for its declared arms and once for `Unexpected`; the arms have no new member.
- **`Unexpected` writes its two members out.** With a `Status` on the base, C# binds the positional parameter of `Unexpected(int Status, string Body)` to the inherited property: `ToString()` loses it, and `unexpected with { Status = … }` does not compile (CS0200). So the record declares `public new int Status`, which reads and sets the one of the base. The status is stored once, and both always agree. `Body` is declared as well, before `Json`, so that the members print in the order they had.
- **The new members are not part of an arm.** `Equals`, `GetHashCode` and `PrintMembers` of the base are as they were. A serializer writes every public property, so the members of the base have `[JsonIgnore]` for `System.Text.Json` and `[IgnoreDataMember]` for Newtonsoft.Json, which many users of the netstandard2.0 build have and which does not know the first one: written with either, to a log or a cache, a result has the form it had, without the headers of the response. The client needs no reference to Newtonsoft.Json for that.
- **A copy reads its own problem.** `Problem` is read on first use and kept, and `with` does not take it along: a copy of `Unexpected` with another `Json` or `Status` has the problem of what it holds. A declared arm that was received has the text of the response as well, and its problem is read from there. So the base remembers the value the client read (`_read`), and a copy with another `Value` is judged by that value: neither the text nor its content type says anything about it. Without that, a caller who takes a detail out of the value would still show it through `Problem`.
- **Reserved names.** An arm with several bodies has a member per type (ADR 0038). A backend type named like a member of the base gets a number there (`Status2`), by the rule for two types of one name.

### Consequences

- **Breaking only for a client with such a type** in an arm with several bodies: `Status`, `Headers`, `IsSuccess`, `Problem` or `ValidationErrors` is `Status2` and so on there. That is why it was decided before 1.0.0.
- **A test that compares public members sees them.** `Assert.Equivalent(expected, received, strict: true)` of xUnit passed for an arm built in code and a received one, and fails on `Headers` now. `==` is unchanged.
- **A later member of the base is not free either.** It can clash with the same kind of member, and is a breaking change then.
