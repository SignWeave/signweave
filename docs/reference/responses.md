[Documentation](../README.md) › Reference

# Responses

What a generated REST method returns, and where its response arms come from: the action's return type, its annotations, the backend's authorization and what the backend declares for the whole API. The guide [Call an endpoint and handle its response arms](../guides/responses.md) shows the code.

## What a REST method returns

An operation's result is built from its response arms: the statuses it declares, each with the body that may come with it. The other sections of this page say where arms come from; this section says what a method returns from them.

**Every method returns a result, in every target.** The result holds the declared arms and the catch-all arm. A method does not throw because of a status, also when the operation declares only one response.

- **TypeScript, Vue, React** (ADR 0013, [ADR 0040](../adr/0040-results-and-helpers-typescript.md)): a method with one success arm returns `Promise<ApiResponse<200, Order> | UnexpectedResponse>`, not `Promise<Order>`. Any other status, also another 2xx, arrives in the catch-all arm ([A success status the operation does not declare](#a-success-status-the-operation-does-not-declare)). [Taking a result apart](#taking-a-result-apart-typescript) shows how to get just the body.
- **.NET** ([ADR 0040, addendum](../adr/0040-results-and-helpers-typescript.md#addendum-2026-12-04-the-net-client-returns-a-result-too-297)): a method returns `Task<OrdersGetResult>`, not `Task<Order>`. `EnsureSuccess()` gives just the body, or throws an `ApiException` ([Taking a result apart](#taking-a-result-apart-net)).

For both families:

- **Every other status** arrives in the catch-all arm, with the response's text.
- **A failure that is no response still throws:** a network error, an abort.
- **A success body that breaks its declared shape throws as well:** a missing body, or a JSON `null` where none is allowed ([below](#a-response-that-may-be-null)).

<!-- snippet: tests/SignWeave.Docs.Tests/Backend/Notebook.cs#get-note -->
```csharp
[HttpGet("{id:int}")]
public Results<Ok<Note>, NotFound<ProblemDetails>> Get(int id)
    => notes.Get(id) is { } note
        ? TypedResults.Ok(note)
        : TypedResults.NotFound(new ProblemDetails { Title = $"There is no note {id}." });
```

<!-- snippet: tests/SignWeave.Docs.Tests/Examples/typescript/responses.ts#arms -->
```ts
export async function findNote(notes: NotesClient, id: number): Promise<Note | undefined> {
    const result = await notes.get(id);

    if (result.unexpected) {
        // The catch-all arm: a status the operation does not declare, with the response's text.
        throw new Error(`GET /notes/${id} answered ${result.status}: ${result.body}`);
    }
    switch (result.status) {
        case 200:
            return result.body;                                 // Note
        case 404:
            console.warn(result.body?.title ?? "Not found");    // ProblemDetails, if the 404 has one
            return undefined;
        case 401:
            throw new Error("Sign in first.");
    }
}
```

Check `unexpected` first: the catch-all arm has `status: number`, which overlaps every declared status, so `status` narrows only once that arm is ruled out (ADR 0020).

<!-- snippet: tests/SignWeave.Docs.Tests/Examples/dotnet/Responses.cs#arms -->
```csharp
public static async Task<Note?> FindNoteAsync(INotebookClient client, int id)
{
    switch (await client.Rest.Notes.GetAsync(id))
    {
        case NotesGetResult.Ok ok:
            return ok.Value;                                            // Note
        case NotesGetResult.NotFound notFound:
            Console.WriteLine(notFound.Value?.Title ?? "Not found");    // ProblemDetails, if the 404 has one
            return null;
        case NotesGetResult.Unauthorized:
            throw new InvalidOperationException("Sign in first.");
        case NotesGetResult.Unexpected unexpected:
            // The catch-all arm: a status the operation does not declare, with the response's text.
            throw new InvalidOperationException($"GET /notes/{id} answered {unexpected.Status}: {unexpected.Body}");
        default:
            throw new InvalidOperationException();
    }
}
```

In .NET the result is an abstract record `<Resource><Action>Result` with one nested record per status, named after the status (`Ok`, `Created`, `Accepted`, `NoContent`, `BadRequest`, `Unauthorized`, `Forbidden`, `NotFound`, `Conflict`, `UnprocessableEntity`, `InternalServerError`, and `Status418` for any other), and `Unexpected(int Status, string Body)`.

## Taking a result apart (TypeScript)

### The arms have names

Each arm of a TypeScript result is one of these object types of `runtime/http-adapter.ts`. A hover or an error message shows the name, not the expanded object:

<!-- illustration: an excerpt of generated types -->
```ts
get(id: number, options?: RequestOptions): Promise<ApiResponse<200, Note> | ApiResponseOptionalBody<404, ProblemDetails> | ApiResponseNoBody<401> | UnexpectedResponse>;
```

| Type | Members | For |
|---|---|---|
| `ApiResponse<S, B>` | `status: S; body: B; unexpected?: false` | a body that is always there, a file (`ApiResponse<200, FileResponse>`) |
| `ApiResponseOptionalBody<S, B>` | `status: S; body?: B; unexpected?: false` | an error arm (ADR 0027), an optional body, a body of no declared type (`B` is `unknown`) |
| `ApiResponseNoBody<S>` | `status: S; unexpected?: false` | an arm without a body |
| `ApiResponseWithKind<S, K, B>` | `status: S; kind: K; body: B; unexpected?: false` | one form of a status with several bodies ([below](#an-arm-with-several-bodies)) |
| `ApiResponseWithoutKind<S>` | `status: S; kind?: undefined; body?: undefined; unexpected?: false` | such a status, answered without a body |
| `ApiResponseNullWithoutKind<S>` | `status: S; kind?: undefined; body: null; unexpected?: false` | such a success status, answered with `null` |
| `UnexpectedResponse` | `status: number; body: string; json?: unknown; unexpected: true` | the catch-all arm |

- **They are plain object types** (type aliases, not interfaces). `r.status`, `r.body`, `r.kind` and `r.unexpected` narrow as before. An arm can be written by hand (`{ status: 200, body: note }`). A result still fits where an index signature is expected, such as `Record<string, unknown>`.
- **Every arm has the headers of its response,** `headers`: a 200 with a body, a 204, an error arm, the catch-all arm, and an arm [marked as handled](http-adapter.md#handled-responses). Read one with `r.headers?.get("Date")`, by name in any case; it is `null` where the response has no such header. Its type is the `headers` of the adapter's response (`{ get(name: string): string | null }`), not the DOM's `Headers`. With the shipped adapter it is the `Headers` of `fetch`; with an [adapter of your own](http-adapter.md#writing-your-own-adapter), whatever its response has.
  - **Optional in the types,** so an arm written by hand, such as a test double, needs none. Every arm the client returns has it.
  - **Not enumerable,** like the mark of `ApiError`: `Object.keys`, `JSON.stringify`, `structuredClone`, a spread copy (`{ ...r }`) and the equality of a test (`toEqual`) leave it out, so two arms with the same members stay equal, as they were. Destructuring reads it: `const { status, headers } = r`. In the .NET client the headers are not part of an arm's equality either. So read a header where the arm arrives and keep the value, not the arm: an arm kept as TanStack Query data loses its headers, or keeps those of an earlier answer, when a refetch shares its structure ([A header of the answer](../guides/tanstack-query.md#a-header-of-the-answer)).
  - **In a browser, across origins,** a response shows only the headers CORS lets through, unless the server names them in `Access-Control-Expose-Headers`.
- **Every arm says which operation it came from,** `operation`: an [`HttpOperation`](http-adapter.md#the-context-of-a-401) with the names of the generated client (`{ controller: "notes", action: "get", anonymous: false }`), the same object the request had. Like `headers` it is optional in the types, there on every arm the client returns, and not enumerable, so an arm written by hand needs none and two arms with the same members stay equal.
- **`ResponseOf<F>`** is the result of a method: `ResponseOf<typeof client.rest.notes.get>`.
- The runtime also has the types the helpers are typed with: `DeclaredResponse` (any declared arm), `AnyApiResponse` (any arm), `DeclaredStatus<R>`, `ArmsOfStatus<R, S>` (what `expectStatus()` gives) and `SuccessBody<R>` (what `ok()` gives). The entry points do not export them, because a call resolves them. Import them from `runtime/http-adapter.ts` if you need one.

### `ok()`, `expectStatus()` and `ApiError`

The runtime has two helpers that take a call and give part of its result. Both throw an `ApiError` for every arm they do not give. The guide shows them in [The value or an error](../guides/responses.md#the-value-or-an-error).

- **`ok(call)`** gives the body of a success. Success is a declared arm with a 2xx status. With several success arms the type is the union of their bodies; an arm without a body gives `undefined`.
- **`expectStatus(call, ...statuses)`** gives the declared arms of the statuses named. You name at least one status. A status the operation does not declare is a compile error at the call site.
- **The catch-all arm always throws** from both, also with a 2xx status: nothing says what its body is.
- **What the call itself throws** (a network failure, an abort) is thrown as it is.

`ApiError` is the error they throw:

- **`status`** is the response's status, and **`response`** is the arm that arrived: a declared arm with its `kind` and typed body, or the catch-all arm with the text in `response.body` and the parsed JSON in `response.json`.
- **`headers`** are the headers of the response, those of the arm (`e.headers?.get("Retry-After")`), as `Headers` of the .NET `ApiException` are. It is `undefined` for an `ApiError` built from an arm written by hand. It is read from the arm, not stored, so `JSON.stringify` leaves it out.
- **`operation`** is the operation that was called, that of the arm. Two operations that fail with the same status look alike otherwise, so an error handler that sees only the error reports it: `report(e.operation?.controller, e.operation?.action, e.status)`. It is `undefined` for an `ApiError` built from an arm written by hand, and is left out of `JSON.stringify`, like `headers`. A network error and an abort are no `ApiError`: `fetch` throws them, and they carry no operation. In .NET the type of `ApiException.Result` names the operation.
- **`problem`** and **`validationErrors`** are the problem the server answered with and its messages per field, whatever operation failed ([The problem of an error](#the-problem-of-an-error)). They are read from the arm when you ask for them, so `JSON.stringify` leaves them out.
- **The message** is `HTTP <status>`, the name `"ApiError"`. `new ApiError(response)` builds one.
- **`ApiError<ResponseOf<typeof client.rest.notes.get>>`** types `response` with the arms of one method. `e instanceof ApiError` gives `ApiError<AnyApiResponse>`.
- **`isErrorOf<typeof client.rest.notes.get>(e)`** checks that `e` is an `ApiError` and gives it that type. It cannot check which call threw: use it where one call can have thrown.
- **Two generated clients in one application** each have their own copy of the runtime. An `ApiError` of one is still an `ApiError` for the other. `instanceof ApiError` and `isErrorOf` look for a mark (`Symbol.for("SignWeave.ApiError")`), not for the class of one copy.
- **`structuredClone` or `postMessage` of an `ApiError`** gives a plain `Error`: the name is `"Error"`, the message stays, and `status` and `response` are lost. `JSON.stringify` keeps `name`, `status` and `response`, but not the message.
- **An unhandled `ApiError` prints its `response`.** Node prints a rejection that nobody handles with the error's members, so the response body ends up in the log. Catch the error where a body may hold data that must not be logged.

`ok`, `expectStatus`, `isErrorOf`, `ApiError` and the types are exported by `runtime/http-adapter.ts` and by the entry point of each target: `client.ts`, `composables/use<Root>Client.ts`, `hooks/use<Root>Client.ts` ([ADR 0040](../adr/0040-results-and-helpers-typescript.md)).

## Taking a result apart (.NET)

### `EnsureSuccess()`

A result with one success arm has `EnsureSuccess()`. It returns the success body, or throws an `ApiException` for every other arm. The same method on the task makes the call one line:

<!-- snippet: tests/SignWeave.Docs.Tests/Examples/dotnet/Responses.cs#ensure-success -->
```csharp
public static async Task<Note?> NoteOrNullAsync(INotebookClient client, int id)
{
    try
    {
        return await client.Rest.Notes.GetAsync(id).EnsureSuccess();   // Note, or an ApiException
    }
    catch (ApiException e) when (e.Result is NotesGetResult.NotFound)
    {
        // e.Status, e.Headers and e.Body (the text) say what arrived; e.Result is the arm.
        return null;
    }
}
```

- **The success** is the declared arm with a 2xx status. Its body is what `EnsureSuccess()` returns: `Note`, a `FileResponse`, `object?` for a body of no declared type.
- **A success without a body** has `void EnsureSuccess()`, and the task version returns a plain `Task`.
- **Several success arms with the same body** share one `EnsureSuccess()`: a 200 and a 201 with a `Note` give that `Note`, whichever arrived. Which status it was is not returned; switch on the arm where that matters. "The same body" means the same type with the same nullability: a 200 `Note` next to a 202 whose body may be absent (`Note?`) is not the same. Several success arms without a body (200 and 204) share a `void EnsureSuccess()`. A file in such an arm follows the rules below.
- **The body of no declared type next to arms without one** (`[ProducesResponseType(200)]` and `[ProducesResponseType(204)]` on an `IActionResult`, #321) share an `EnsureSuccess()` that returns `object?`: the body of the 200, null for the 204, as for a 200 without content. Switch on the arm to tell the statuses apart. Only the untyped body: a typed one next to none has no `EnsureSuccess()`.
- **The catch-all arm `Unexpected` is always thrown,** also with a 2xx status: nothing says what its body is.
- **A file in an arm that is thrown is disposed** before the exception leaves `EnsureSuccess()`. A file that is the success is yours to dispose.
- **A file is yours as long as you do not call `EnsureSuccess()`.** Every arm that holds a `FileResponse` keeps the response open, the error arms too. If you switch on the arm instead, dispose the file in every arm that has one. A 404 with a file that nobody disposes keeps its connection open.
- **No `EnsureSuccess()`** where the result has no success arm, success arms with different bodies (another type, another nullability, a typed body next to none: a 200 `Note` and a 204, an untyped body next to a typed one), or a success arm with several forms that the client tells apart ([An arm with several bodies](#an-arm-with-several-bodies)). The result's XML comment says which. Match on the arms there. None of the two sample backends has such an operation.
- **The task version** is in `ApiResultExtensions`, in the root namespace of the client, next to `ApiException`. It awaits with `ConfigureAwait(false)`.
- **A type of the backend may have the name of an arm** (`Ok`, `NotFound`, `Unexpected`, …) or of a client type (`ApiResult`, `ApiException`, `ApiProblem`, `ApiResultExtensions`). Inside a result, the client writes the backend's types with their namespace, so each arm still holds the backend's type.

### Calls that compile but act differently

A call whose value you use as the old type does not compile any more, so the compiler finds it. These calls still compile, but they stopped reporting errors. Each one needs `.EnsureSuccess()`:

- **`await client.Rest.Notes.DeleteAsync(id);`** for a method that returned `Task`. It no longer throws for an error status: the result is dropped, and the error with it.
- **`var x = await …` or `object? o = await …`.** The variable holds the result record now, not the value. If the success is a file, the `FileResponse` inside is never disposed and keeps its connection open.
- **`catch (HttpRequestException e) when (e.StatusCode == HttpStatusCode.NotFound)`.** Without `EnsureSuccess()` nothing throws, so the `catch` never runs.

To find them, list every awaited call of the client that has no `EnsureSuccess`, and check each line:

```
git grep -n -e "await .*Async(" --and --not -e "EnsureSuccess" -- "*.cs"
```

A call without its own `await` is affected just the same, and this search misses it: `Task.WhenAll(ids.Select(id => c.DeleteAsync(id)))`, a `Func<Task>`, a retry lambda, a call split over lines. The wider search lists those too:

```
git grep -n -e "Async(" --and --not -e "EnsureSuccess" -- "*.cs"
```

### `ApiException`

`ApiException` is what `EnsureSuccess()` throws. It lives in the root namespace of the client.

- **It is an `HttpRequestException`.** A `catch (HttpRequestException)` written for the old methods still catches it. In the client's `net8.0` and `net10.0` builds its `StatusCode` is set as well. The `netstandard2.0` build cannot set it, because the property came with .NET 5, so `StatusCode` is `null` there. An app on .NET 5, 6 or 7 uses that build; before this release `StatusCode` was set there. `Status` is set in every build: read that one.
- **`Status`** is the status that arrived, also for an arm that stands for several (an action that says nothing about its success takes any 2xx, [below](#a-success-status-the-operation-does-not-declare)).
- **`Headers`** are the headers of the response and of its content, by name, in any case: `e.Headers["x-request-id"]`.
- **`Body`** is the text of the body. It is `null` where the client did not read it as text: a file, or a body of no declared type; then the value is in `Result`. It is also `null` for a success body read from the stream, which only `ToException()` of a success arm gives you.
- **`Result`** is the arm that arrived, with its typed body: `e.Result is NotesGetResult.NotFound { Value: var problem }`.
- **`Problem`** and **`ValidationErrors`** are the problem the server answered with and its messages per field, whatever operation failed ([below](#the-problem-of-an-error)).
- **`ToException()`** on any arm builds the same exception, for a `switch` that throws for the arms it does not handle: `default: throw result.ToException();`.
- **`new ApiException(status, body, headers, result)`** builds one, for tests and fakes.
- **Each generated client has its own `ApiException`.** A file that imports two generated clients cannot use the bare name: it is ambiguous there (CS0104). Name the exception by an alias (`using ShopError = Shop.Client.ApiException;`) or by its full name (`catch (Shop.Client.ApiException e)`). `catch (HttpRequestException)` catches the exceptions of both clients.

### What every result has

`ApiResult`, in the root namespace of the client, is the base of every result. Code that handles the results of several operations alike takes an `ApiResult`, and needs neither the arms nor an exception:

- **`Status`** is the status that arrived, also for an arm that stands for several. An arm built in code has the status it stands for.
- **`Headers`** are the headers of the response and of its content, by name, in any case. They are empty for an arm built in code.
- **`IsSuccess`** is true for an arm with a 2xx status that the operation declares. It is false for `Unexpected`, also with a 2xx, because nothing says what its body is; `EnsureSuccess()` throws there.
- **`Problem`** and **`ValidationErrors`** are those of the `ApiException` ([below](#the-problem-of-an-error)), and `null` for a success.
- **`ToException()`** builds the `ApiException`.
- **A copy** made with `with` is of the same response: it has its status and its headers. `Problem` and `ValidationErrors` are read from what the copy holds: `conflict with { Value = masked }` has the problem of `masked`.

These members say something about the response and are not part of the arm. Two arms are equal when their type and their own members are, whatever the status, the headers and the text they were read from. `ToString()` does not show them. An arm written as JSON with `System.Text.Json` or Newtonsoft.Json does not have them either: they carry `[JsonIgnore]` and `[IgnoreDataMember]`, so another serializer leaves them out if it follows one of the two. Code that reads the public properties of an arm by reflection sees them, such as a test with xUnit's `Assert.Equivalent(expected, result, strict: true)`: an expected arm built in code has no headers, so compare the arms with `==` or `Assert.Equal`, or compare their `Value`. Only `Unexpected` has a `Status` of its own: it is compared, printed and written as before, `unexpected with { Status = 504 }` gives a copy with another one, and it is always the same as the `Status` of the base.

A backend type named like one of these members (`Status`, `Headers`, `IsSuccess`, `Problem`, `ValidationErrors`) gets a number where [an arm with several bodies](#an-arm-with-several-bodies) names a member after it: `Status2`.

## The problem of an error

An error of any operation says which problem the server answered with ([RFC 9457](https://www.rfc-editor.org/rfc/rfc9457), what ASP.NET Core writes as `ProblemDetails`), so that one place in an application can show the errors of every call. The guide has [an example in both languages](../guides/responses.md#one-error-display-for-the-whole-application).

| | TypeScript, on `ApiError` | .NET, on `ApiException` and [every result](#what-every-result-has) |
|---|---|---|
| The problem | `problem?: ApiProblem` | `ApiProblem? Problem` |
| Its members | `type`, `title`, `status`, `detail`, `instance`, each optional and nullable, and every other member under its own name as `unknown` | `Type`, `Title`, `Status`, `Detail`, `Instance`, each nullable, and every other member in `Extensions`, as a `JsonElement` |
| The messages per field | `validationErrors?: Readonly<Record<string, readonly string[]>>` | `IReadOnlyDictionary<string, IReadOnlyList<string>>? ValidationErrors` |

`ApiProblem` is a type of the client. It does not depend on what the backend declares, and the generated `ProblemDetails` of a backend that has one stays a type of its own.

**When a body is a problem.** The rule is the same in both languages, and the same for a declared arm and for the catch-all arm:

1. The response says that it is JSON: its content type is `application/json` or ends with `+json`. A response without a content type is tried on every arm the operation declares, one declared without a body included, except an arm whose body is a string or has no type (`typeof(object)`): there nothing says that the text is JSON.
2. The body is a JSON object.
3. The content type is `application/problem+json`. Or, for any other JSON, at least one of `type`, `title` and `detail` is a string, and none of the five members has another type than RFC 9457 gives it: `status` a whole number (or the text of one, see below), the others strings, each of them `null` or absent otherwise. The content type alone would not do: `TypedResults.NotFound(new ProblemDetails { … })` arrives as `application/json`.

Everything else gives `undefined` in TypeScript and `null` in .NET, and never throws: an empty body, malformed JSON, plain text, HTML, a file, an array, an object like `{ "code": 7, "message": "…" }`.

- **With `application/problem+json` the server's word counts,** also where a member has another type than it should. TypeScript hands out the member as it was sent; .NET gives `null` for it.
- **A backend that writes numbers as strings** (`NumberHandling = JsonNumberHandling.WriteAsString` in its JSON options) writes the `status` of a `ProblemDetails` as `"404"`. The client takes such a text for the number, in both languages, with `application/problem+json` and any other JSON, and without knowing the options of the backend: `problem.status` is `404`. It has to be the number as a server writes it; `"open"`, `"0404"` or `"404.0"` is another type. The typed body of the arm (`response.body`, `Value`) is not touched: in TypeScript its `status` is the text there, as its type says.
- **In TypeScript `problem` is the body itself,** no copy, except where the body has the status as a text: there it is a copy with the number, made when `problem` is read first. It is the same one each time, and does not show a later change of the body. In .NET it is read on first use, from the text the exception or the result holds already.
- **An error arm declared without a body can have a problem:** the 401 and 403 of an authorized operation, a `NotFound()` that the framework fills. Its type and its members stay as they are. In TypeScript the client reads such a body where its content type is JSON or missing, and waits for its end as it does for a declared one; a body of any other content type it lets go of. .NET has read the text already. The same holds for an arm declared as a string whose response is a JSON object: a 400 from model validation next to `[ProducesResponseType<string>(400)]`.
- **A success is no error:** the arm of a declared 2xx has no problem, although its body may have a `title`. A 2xx that nobody declares throws as well, and it may be such a body, so there only `application/problem+json` makes it a problem.
- **`status` is what the problem says.** The status that arrived is the `status` of the error; a proxy can change one and not the other.

**The messages per field** are the member `errors` of the problem, with the keys as the server sent them (`Name`, `Items[0].Amount`, `$.price`, the empty key for the model as a whole), each with all its messages.

- **A key whose value is no list of strings is left out.** The others stay.
- **`errors` of another shape gives `undefined` (`null`):** a list (`"errors": ["…"]`), a text, or an object in which no key has a list of strings. The problem is there all the same, with `errors` as the server sent it. An empty object gives an empty map.
- **Only a problem has them.** An error type of the backend's own with an `errors` and no `title` is not read.

**An arm or an error built in code** has the problem of its value, so a test double behaves like the server: `new ApiError({ status: 409, body: { title: "Taken" } })`, `new ItemsCreateResult.Conflict(problem).ToException()`, `new ApiException(409, text)`. Without a content type it is judged by the body alone. For the catch-all arm, set the JSON (`json`, `Json`), as the client does; its text alone is not read. .NET writes a value with the JSON options a client has by default.

## A `string` response

A controller writes a `string` in two ways, and the request can decide which:

<!-- illustration: backend actions and what they write -->
```csharp
[HttpGet("name")] public ActionResult<string> Name() => "plain";    // text/plain: plain
[HttpGet("typed")] public Ok<string> Typed() => TypedResults.Ok("plain");   // application/json: "plain"
```

| The action | What the server writes |
|---|---|
| Returns `string`, `Task<string>` or `ActionResult<string>`, or `Ok("…")` behind `IActionResult` | `text/plain`, the text as it is. With `Accept: application/json` and nothing else: `application/json`, a JSON string. |
| The same with `[Produces("application/json")]` on the action or the controller | Always a JSON string. |
| Returns a typed result: `Ok<string>`, `Results<Ok<string>, NotFound>` | Always a JSON string. |
| Writes the content itself: `Content("…")` | The content type the action gives it, `text/plain` without one. |
| Returns `null` | 204 without a body; a typed result (`Ok<string?>`) answers 200 without a body. |

`[ApiController]` changes none of this. `fetch`, and with it the shipped adapter, sends `Accept: */*`, and `HttpClient` sends no `Accept`; for both the first row is text. An `Accept` header that lists `*/*` next to `application/json` is no preference for MVC either.

So a client does not predict the form, it reads what arrives: **an arm whose body is a `string` is read by the response's content type.** A JSON content type (`application/json`, `+json`) is parsed, and anything else is the text as it is, so `"123"` stays a string and text with quotes keeps them. That holds for every arm of a result, in TypeScript (`stringBody` of the runtime) and in .NET.

- **JSON has to be a string.** A JSON content type with an object or a number for a declared `string` is an error on a success arm: a `TypeError` in TypeScript, a `JsonException` in .NET. So is the JSON `null` where the return type is not `string?`: a `TypeError` in TypeScript, an `InvalidOperationException` in .NET.
- **A response without a content type** comes from an HTTP adapter of your own that returns no headers, or has no body. Nothing says that its text is JSON, so it is taken as it is. An adapter has to report the response's `Content-Type`.
- **Text in another charset than UTF-8** (`Content("…", "text/plain", Encoding.Latin1)` answers `text/plain; charset=iso-8859-1`) is decoded with the charset the content type names. In TypeScript that needs `TextDecoder` and the adapter's `blob()`; a charset the platform does not know is read as UTF-8 there. In .NET `HttpContent` decodes the text, and a charset .NET does not know makes the call throw an `InvalidOperationException`, for an error arm and the catch-all arm too. On .NET (not .NET Framework) that includes `windows-1252` and other code pages, unless the application calls `Encoding.RegisterProvider(CodePagesEncodingProvider.Instance)`.
- **`null` is `null` where the return type is `string?`** ([below](#a-response-that-may-be-null)). The empty string is an empty 200 as text, and arrives as `""`.
- **An error arm** is read the same way and never throws for a body of another form (below): `BadRequest("reason")` behind `[ProducesResponseType<string>(400)]` has the body `reason`, whether the server wrote it as text or as JSON. The body is absent when the response has none, or says it is JSON and is no string.
- **Only a `string`:** every other body is JSON whatever the request accepts, a `Guid` or a date included.

## A response that may be null

An action that finds nothing often returns `null`. What the server then writes depends on the result type and on the backend's formatters, and it is never the declared body:

<!-- illustration: backend actions that answer null -->
```csharp
[HttpGet("{id}")] public ActionResult<Item?> Find(int id) => items.Find(id);       // null when there is none
[HttpGet("typed/{id}")] public Ok<Item?> Typed(int id) => TypedResults.Ok(items.Find(id));
```

| The action returns `null` as | Default | Without the no-content formatter (`TreatNullValueAsNoContent = false`, or the formatter removed) |
|---|---|---|
| `T?`, `Task<T?>`, `ValueTask<T?>`, `ActionResult<T?>`, `Ok(null)` behind `IActionResult` | 204 without a body | 200 with the JSON `null` |
| `string?` in those forms | 204 without a body | 200 `text/plain` without a body, the same bytes as for `""`; the JSON `null` when the request accepts JSON only |
| a typed result: `Ok<T?>`, `Results<Ok<T?>, NotFound>` | 200 without a body | the same |

**Where the action's return type may be null, the success arm's body is `T | null`** (`T?` in .NET), and a 204, an empty 200 and the JSON `null` all arrive as `null`:

<!-- illustration: an excerpt of generated types -->
```ts
find(id: number, options?: RequestOptions): Promise<ApiResponse<200, Item | null> | UnexpectedResponse>;
typed(id: number, options?: RequestOptions): Promise<ApiResponse<200, Item | null> | UnexpectedResponse>;
```

- **May be null** is a nullable value type (`int?`), an annotated reference type (`Item?`, `string?`, `List<Item>?`), and a reference type of code that is compiled without nullable annotations: nothing says that such a reference is never null. It is read through `Task<>`, `ValueTask<>`, `ActionResult<>` and the typed results, for every body type.
- **An annotation cannot say it.** `[ProducesResponseType<Item>(200)]` on an `IActionResult` names a type and nothing about null, so that body is not nullable. An annotation without a type takes the declared return type, nullable as it is.
- **In a result** the 204 of MVC is the `null` of the 200 arm: `{ status: 200, body: null }`, `Ok(null)`. Not where the operation declares a 204 of its own.
- **Where the return type may not be null,** the 204 that MVC writes for `null` is a status the operation does not declare: it arrives in the catch-all arm, and `ok()` and `EnsureSuccess()` throw for it. A declared success status without its body, or with the JSON `null`, makes the call itself throw, with an error that says what arrived: `The response has status 200 and no body, where the operation declares one.`, or `The response is the JSON null, where the operation declares a body that is not nullable.` TypeScript throws a `SyntaxError` for the first and a `TypeError` for the second, .NET a `JsonException` and an `InvalidOperationException`.
- **A `string`:** an empty 200 is the empty string, nullable or not, because that is how a server writes `""` as text. So a backend without the no-content formatter cannot tell a null string from an empty one in `text/plain`, and neither can a client; with it, null is 204 and arrives as `null`.
- **Optional and nullable are two things:** a body that may be absent because a second result has none (`Results<Ok<Item>, Ok>`) is `Item | undefined`, as before.

## A body nobody declares

An action that returns `IActionResult`, `ActionResult` or `IResult` without a typed success annotation, or a result class that carries a value (`OkObjectResult`, `CreatedResult`, `BadRequestObjectResult`), says nothing about the body it writes (warning `SW2006`). The client hands that body out untyped, as it arrives ([ADR 0019, addendum](../adr/0019-response-annotations.md)).

**Any 2xx status is the success** when nothing says the status either: `IActionResult`, `ActionResult`, `IResult`, and a result class whose status only the action knows (`ObjectResult`, `JsonResult`, `ContentResult`, `StatusCodeResult`). The TypeScript, Vue and React clients take every 2xx status as that arm, with the status that arrived ([ADR 0040](../adr/0040-results-and-helpers-typescript.md)). Its status is `SuccessStatus`, the union of the numbers 200 to 299. The arms of declared error statuses keep their exact statuses. Once `r.unexpected` is ruled out, `r.status === 404` still narrows to the 404 arm. A status outside 2xx that nothing declares is still the catch-all arm. The .NET client does the same: every 2xx goes into that action's `Ok` arm, and `ApiException.Status` shows which one arrived. A result class that says its status (`OkObjectResult`: 200, `CreatedResult`: 201, `AcceptedResult`: 202) keeps that status, in every client.

<!-- illustration: an excerpt of generated types -->
```ts
export(options?: RequestOptions): Promise<ApiResponseOptionalBody<SuccessStatus, unknown> | UnexpectedResponse>;
expire(options?: RequestOptions): Promise<ApiResponseOptionalBody<SuccessStatus, unknown> | ApiResponseNoBody<401> | UnexpectedResponse>;
```

`ok()` gives such a body as `unknown`, and `undefined` for a 204. `expectStatus()` takes any 2xx status for such an operation (`expectStatus(call, 204)`), next to the statuses it declares, and lets through only the ones named. It checks the status at run time only: the arm it returns still has the type `SuccessStatus` as its `status`, also for `expectStatus(call, 204)`. In .NET the case has `object? Value` (`Ok(object? Value)`), and `EnsureSuccess()` returns it as `object?`. What the value is depends on the response's content type:

| The response | TypeScript | .NET |
|---|---|---|
| JSON (`application/json`, `+json`) | the parsed value, the JSON `null` included | a `JsonElement` (`ValueKind.Null` for the JSON `null`) |
| `text/*` | a `string` in the charset it names, `""` for an empty one | a `string` |
| anything else, also no `Content-Type` | a [`FileResponse`](files.md#file-downloads) | a [`FileResponse`](files.md#file-downloads): dispose it |
| no body: 204, an empty 200, a body without a `Content-Type` that ends before its first byte, `HEAD` | `undefined` | `null` |
| an event stream (`text/event-stream`) | `undefined`: not read, the stream is let go of | `null`: not read, the response disposed |

- **JSON that does not parse** is an error on a success status, as for a declared body (a `SyntaxError`, a `JsonException`), and no body on an error status.
- **The type of the value is yours to check.** In TypeScript `isFileResponse` of the runtime tells a file from a parsed JSON object that has the same members; in .NET `Value is FileResponse file`, `Value is JsonElement json`, `Value is string text`. Read a `JsonElement` with the options the client deserializes with ([below](#an-arm-with-several-bodies)).

  <!-- snippet: tests/SignWeave.Docs.Tests/Examples/typescript/files.ts#untyped-body -->
  ```ts
  export async function describeBody(body: unknown): Promise<string> {
      // A file: the body of a file result, or a body nobody declares that is neither JSON nor text.
      // A parsed JSON object with a fileName is none.
      if (isFileResponse(body)) {
          await body.stream().cancel();                   // only the headers were wanted
          return `file ${body.fileName ?? "without a name"}`;
      }
      if (typeof body === "string") return `text of ${body.length} characters`;
      return body === undefined ? "no body" : `JSON ${JSON.stringify(body)}`;
  }
  ```
- **A file is handed out unread,** as a file result is: only the headers are awaited, and for a body without a `Content-Length` its first chunk, which tells a file from no body. A text is read whole: an untyped `text/plain` body that never ends never returns; consume such an endpoint outside the client, with `fetch` on its URL and the response's stream.
- **Next to another body of its status** (a `BadRequestObjectResult` next to a [global](#one-error-body-for-the-whole-api) 400 type) the untyped body makes the arm one no client tells apart (`SW2004`): `body?: unknown`, `object? Value`, read the same way, so a JSON body of the other type arrives as parsed JSON (a `JsonElement`).
- **A declared `object`** (`ActionResult<object>`, a return type `object`) is no untyped body: it names a type, JSON, and is read as JSON only. A text or a file such an action answers with makes the success arm throw (`SyntaxError`, `JsonException`). Declare what it writes, or return `IActionResult` to have it read by its content type.
- **`StatusCodeResult`** (`StatusCode(202)`) never writes a body: its success has none, whatever status the action gives it.
- **To get a typed body,** return a type that says it (`ActionResult<Item>`, `FileContentResult`, `Results<Ok<Item>, NotFound>`), or declare it: `[ProducesResponseType<Item>(200)]`, `[Produces(typeof(Item))]`. A success status declared without a type (`[ProducesResponseType(201)]`) keeps the untyped body under that status, optional, read as above, a file included, and warning `SW2006` stays (#321); `[ProducesResponseType(typeof(void), 201)]` and `[ProducesResponseType(204)]` declare a status without a body.
- **A success annotation without a type narrows the statuses:** the operation then has the statuses the annotations declare, not any 2xx. `[ProducesResponseType(200)]` on an action that answers `NoContent()` makes that 204 a response the client does not expect (TypeScript: the catch-all arm; .NET: the `Unexpected` case, for which `EnsureSuccess()` throws an `ApiException`). Declare every success status the action answers: `[ProducesResponseType(200)]` and `[ProducesResponseType(204)]`.

A body a method does not read is let go of: a body the server sends on a success arm declared without one (a value behind `[ProducesResponseType(typeof(void), 201)]`), and one with a content type other than JSON on such an error arm. JSON on an error arm declared without a body (the framework's `ProblemDetails` behind `[ProducesResponseType(typeof(void), 404)]`) is not in the arm either, but [the error has its problem](#the-problem-of-an-error). TypeScript cancels it through the response's `body`, which an adapter on `fetch` has; .NET disposes the response.

## A success status the operation does not declare

A typed action can still answer a success status that it does not declare. For example, an `ActionResult<Item>` action declares a 200 but returns `CreatedAtAction(…)`, which answers 201. The generated clients do not expect that 201:

- **TypeScript, Vue, React:** it is the catch-all arm, with the body as text, and `ok()` throws for it.
- **.NET:** it is the `Unexpected` case, and `EnsureSuccess()` throws for it.

Generation warns about this with `SW2024`, for every target, where it can see it for certain (#298):

```text
warning SW2024: Items.Create: The action returns CreatedAtAction(…), which answers status 201, but the operation declares no 201. … or with [ProducesResponseType(typeof(Item), 201)].
```

The message ends with the annotation to add. It is `[ProducesResponseType(typeof(Item), 201)]` where the call writes a value whose type an annotation can name, and `[ProducesResponseType(201)]` otherwise, for example for an anonymous type or a type parameter. This form works on every target framework. A return type that has the status (`Results<Ok<Item>, Created<Item>>` with `TypedResults`) ends the warning as well.

**What it reads.** Only what the `return` statements of the action itself return. That includes an action the controller inherits from a base class, and a value behind `?:`, a switch expression, a cast or `await`, or inside `if`, `switch` and `try`. It counts:

- `Created`, `CreatedAtAction`, `CreatedAtRoute` (201), `Accepted`, `AcceptedAtAction`, `AcceptedAtRoute` (202) and `NoContent` (204), of `ControllerBase`, `TypedResults` or `Results`;
- `StatusCode(n)` and `StatusCode(n, value)` with a constant 2xx `n`;
- `new CreatedResult(…)` and the framework's other result classes for these statuses, and `new StatusCodeResult(n)` with a constant 2xx `n`.

**What it does not read.** A method the action calls (a helper, also one of a base class), a filter, a local function or a lambda. A status that is not a constant. An error status: a 404 nobody declares is still a response the clients do not expect, and no warning says so.

**What counts as declared.** Any arm of the operation with that status: an annotation on the action, its controller or a base class, the return type, a result class, a global arm or an authorization arm. A 204 also counts where the 200's body may be null ([A response that may be null](#a-response-that-may-be-null)). An action that says nothing about its success (`SW2006`) takes every 2xx, so it never gets `SW2024`.

**Under an API convention.** The statuses an [API convention](#api-conventions) declares are arms of the operation, so they count as declared. Where the convention does not declare the status, the message names the convention and the statuses it declares:

```text
warning SW2024: Items.Create: The action returns Accepted(…), which answers status 202, but the operation declares no 202: the API convention DefaultApiConventions.Create that applies to the action declares 201, 400. … or on the action with [ProducesResponseType(typeof(Item), 202)] together with the convention's statuses, since an annotation there replaces the convention.
```

Where SignWeave cannot read the whole convention, it may declare the status, and the message says that and why:

- a convention type of `[ApiConventionType]`, or the method `[ApiConventionMethod]` names, cannot be resolved (for example a type that does not compile);
- the convention method has an attribute derived from `ProducesResponseTypeAttribute`: its status is set in its constructor, which SignWeave does not run.

```text
warning SW2024: Items.Create: The action returns CreatedAtAction(…), which answers status 201, but the generated client has no 201 for it. An API convention applies to the action and may declare the status, but SignWeave cannot read all of it: Custom.Create has [CreatedResponseAttribute], a class derived from ProducesResponseTypeAttribute, whose status SignWeave cannot read. … [ProducesResponseType(typeof(Item), 201)].
```

**Declare all the action's statuses, not only the missing one.** An annotation on the action switches the convention off for that action. So adding only the missing status removes the others: `DefaultApiConventions.Post` declares 201, 400 and a default response, and with only `[ProducesResponseType(201)]` on the action the 400 and the default response are gone from OpenAPI (Swagger). The generated clients lose the convention's 400 as well, except where [model validation](#400-from-model-validation) gives the operation one; they have no arm for a default response in either case. Copy the convention's statuses onto the action as well.

The warning reports each status once per operation, with the operation as its subject. It changes nothing in the generated clients. If the caller is meant to read the status as unexpected, accept the warning in a baseline.

## Streams

The generated clients cannot read a stream. Server-sent events (`text/event-stream`) never end, so a call that read them would never return. **You cannot call an action that visibly streams through a client.** Warning `SW2019` names the action and its URL.

- **TypeScript, Vue, React:** the operation has a member with `url` only ([The URL of an operation](typescript-client.md#the-url-of-an-operation)). `client.rest.orders.events.url(id)` gives the URL, built with the same rules and the same base URL as a call. `client.rest.orders.events(id)` does not compile. Open an `EventSource` or a `fetch` on the URL. When the clients support streams, the member can become callable without changing anything else.
- **.NET:** the operation has an `…Url` method only, and no `…Async` method ([The URL of an operation](dotnet-client.md#the-url-of-an-operation)). Read the stream with `HttpClient` and `SseParser` of `System.Net.ServerSentEvents` on that URL.
- **`inspect --explain`** shows the action as generated, with its URL only, for every target.

The Vue sample opens an `EventSource` on the status stream of an order:

<!-- snippet: samples/frontends/vue/src/views/Order.vue#vue-event-source -->
```ts
// The client cannot read a stream, but it knows the stream's URL: url builds it as a call
// would, with the base URL. Nothing is sent until the EventSource opens it.
const statusEvents = ref<OrderStatus[]>([]);
let events: EventSource | undefined;
onMounted(() => {
    events = new EventSource(ordersClient.value.events.url(props.id));
    events.onmessage = (e: MessageEvent<string>) => {
        statusEvents.value = [...statusEvents.value, JSON.parse(e.data) as OrderStatus];
    };
});
onUnmounted(() => events?.close());
```

- **Detected** from the signature and the attributes: a `ServerSentEventsResult<T>` return type (`TypedResults.ServerSentEvents`), also in a `Task`, a `ValueTask` or a `Results<…>` (the whole operation, not one arm), and `text/event-stream` named by `[Produces]` or `[ProducesResponseType]` on the action or its controller, whatever type the annotation names.
- **Only what forms the URL is kept:** the route values and the query parameters. The body, the form, the header parameters and the responses are none of a client's business, so a type only they use is not generated. A controller whose actions all stream still has a client, with URL members only.
- **Not detected:** an action that only its code makes a stream, a `Task` that sets `Response.ContentType` and writes to `Response.Body`. It is generated as a method whose success arm has no body, with no warning. Declare `[Produces("text/event-stream")]` on it to get a `url` member and the warning instead.
- **An event stream is never read where a client has a choice:** a success arm without a body lets go of it, an untyped body is `undefined` (`null`), and on a status the operation does not declare the catch-all arm has an empty body text. In .NET the catch-all case does so for an operation sent with `ResponseHeadersRead` (one with a file or an untyped body).
- **`IAsyncEnumerable<T>`** is no stream on the wire: MVC writes it as one JSON array, which the client reads as a list.
- **An undetected stream called through the .NET client in a loop is slow:** after the response is disposed, `SocketsHttpHandler` drains what the server still sends for up to its drain timeout (`ResponseDrainTimeout`, 2 seconds by default) before it closes the connection, and that connection is not free meanwhile; where few connections per server are allowed (`MaxConnectionsPerServer`), a further call can wait that long.

What still never returns, by design or because nothing shows the stream:

- **A body that never ends where a client reads one:** a `text/plain` (or JSON) body of an untyped arm, an undetected event stream on a success arm declared with a type, or on an error arm declared as a `string`. TypeScript reads such a body to its end; abort it with `options.signal`.
- **In .NET, an operation sent without `ResponseHeadersRead`** (one with neither a file nor an untyped body, such as an undetected stream, whose success arm has no body) buffers the whole response within `SendAsync`: `HttpClient.Timeout` and the token end it.

Consume such endpoints outside the client: `EventSource` or `fetch` and the response's stream, `HttpClient` with `ResponseHeadersRead` and `SseParser` in .NET.

## Navigation results

An action that answers with a redirect, a challenge, a sign-in or a sign-out (`RedirectHttpResult`, `ChallengeHttpResult`, `SignInHttpResult`, `SignOutHttpResult`, `RedirectResult`, `ChallengeResult`, …) answers with a navigation: what arrives is decided at run time, by the redirect or by the authentication scheme. Measured with the cookie scheme on .NET 10:

| Result | `[ApiController]` | Without `[ApiController]` |
|---|---|---|
| A redirect | 302 with `Location` | 302 with `Location` |
| A challenge | 401 with `Location` (the login page) | 302 to the login page |
| A sign-in or a sign-out | 200 with `Set-Cookie`; with a redirect URI: 302 with `Location` and `Set-Cookie` | the same |
| A challenge, a sign-in or a sign-out without an authentication scheme | 500 | 500 |

- **The operation keeps its client method,** with its arms as before: a call sends the request, and a sign-in through it sets its cookie (in .NET, an `HttpClient` keeps it for the next call by default).
- **A client that follows redirects gets what the target answers.** `fetch` and `HttpClient` follow by default, so the 302 never arrives: the call returns what the redirect's target answers, which the client cannot type. That is an untyped success, an arm of the operation that happens to have the target's status (a login page that does not exist is the operation's 404), or the catch-all arm. A 3xx arm that an annotation declares (`[ProducesResponseType(302)]`) arrives only through an `HttpAdapter` or an `HttpClient` that does not follow redirects. A browser that follows a redirect to another origin needs CORS there as well.
- **To navigate, open the operation's URL:** `url` on the TypeScript member (`window.location.assign(client.rest.account.login.url({ returnUrl }))`), the `…Url` method in .NET ([The URL of an operation](typescript-client.md#the-url-of-an-operation)).
- **Warning `SW2028`** names each such operation, where the return type shows the result: the type itself, a member of `Results<…>` at any depth, also in a `Task` or a `ValueTask`, and an MVC class as the return type. An `IActionResult` whose code returns `Redirect(…)` is not seen; it keeps `SW2006`.
- **No query for a `GET` that answers with nothing else on success** ([TanStack Query](../guides/tanstack-query.md)): such an operation is a mutation by default, because a query would send it again on every mount, focus and retry. A success beside it keeps the query: a member such as `Ok<Item>` in `Results<…>`, a success annotation of the action or the controller, an API convention with a 2xx, or a result type of the backend's own that declares one through `IEndpointMetadataProvider` (a class derived from `RedirectResult`). A sign-in by `POST` is a mutation, as every `POST` is.
  - **A redirect to a resource** was a query, and its data was what the target answered (a `GET` that redirects to `/items/1` gave the item, untyped). To keep that query, list the action in `operations.queries` of `signweave.yaml` (`MyApp.Api.ItemsController.Latest`), or put `[ClientQuery]` on it.
  - **To keep it a mutation** whatever is annotated later (a success annotation, the remedy of `SW2006`, makes it a query again), list it in `operations.mutations` or put `[ClientMutation]` on it. On such an action neither is reported as without effect (`SW2034`, `SW5005`, `SW5006`).
- **The shapes stay what they were.** Where the return type is the navigation itself, or a `Results<…>` of navigations only, the success is any 2xx, untyped. In a `Results<…>` with other arms, the navigation is no arm: where none of the others is a success, `ok()` returns `never` in TypeScript and there is no `EnsureSuccess()` in .NET, so read the status of the result.
- **`ForbidHttpResult` and `ForbidResult` are the 403 arm,** as the 403 that authorization derives is, although the cookie scheme answers both with a redirect to its access-denied page on a controller without `[ApiController]` (and with a 403 with `Location` on one).

## 401 and 403 from `[Authorize]`

The authentication/authorization middleware answers before your action runs, so its 401 and 403 aren't in the action's `Results<…>`. SignWeave derives them from the same metadata ASP.NET evaluates, on the action, the controller and its base classes: `[Authorize]` and subclasses of `AuthorizeAttribute`, an attribute of your own that implements `IAuthorizeData`, and one that carries its requirements itself (`IAuthorizationRequirementData`).

- **401 (no body):** added when the endpoint requires authentication.
- **403 (no body):** added as well when there is an authorization requirement: a `Policy`, `Roles`, a custom `AuthorizeAttribute` subclass or `IAuthorizeData` attribute, or an attribute with `IAuthorizationRequirementData`. `[Authorize]` alone, or with only `AuthenticationSchemes`, can't produce a 403.
- **`[AllowAnonymous]`:** anywhere, it removes both.
- **Merging:** derived arms merge with your own arms of the same status. A `ForbidHttpResult` in the handler and a derived 403 become one arm. With [status code pages that write ProblemDetails](#empty-errors-filled-by-status-code-pages), a derived arm next to a body of your own for its status has their `ProblemDetails` as well.
- **The 401 is an arm:** callers handle it like any other status. In .NET it is an arm of the result, and `EnsureSuccess()` throws an `ApiException` for it.
- **Anonymous operations:** an operation that gets no derived 401 is anonymous, and its TypeScript requests say so (`operation.anonymous`). The shipped adapter's `onUnauthorized` is not called for it: a 401 the action answers itself, a wrong password on a sign-in, reaches the caller as that action's 401 arm ([Anonymous operations](http-adapter.md#anonymous-operations)). The model has this decision as `RestOperation.Authorization`; the arms are derived from it.

SignalR hubs are not covered here; see [Hub clients](hub-clients.md#what-is-read-from-a-hub).

### Authorization without an attribute

A fallback policy, `MapControllers().RequireAuthorization(…)` and an `AuthorizeFilter` among MVC's global filters require authorization without any attribute. SignWeave detects them in the backend's source and derives the same arms from them (ADR 0032, and the addendum of ADR 0018 for the filter):

<!-- illustration: backend configuration that is detected -->
```csharp
builder.Services.AddAuthorization(o =>
    o.FallbackPolicy = new AuthorizationPolicyBuilder().RequireAuthenticatedUser().Build());
// or
app.MapControllers().RequireAuthorization("staff");
// or
builder.Services.AddControllers(o => o.Filters.Add(new AuthorizeFilter()));
```

- **A fallback policy** applies to the operations without authorization metadata of their own. An operation under `[Authorize]` is not affected by it, as in ASP.NET Core.
- **A referenced project** may set up the fallback policy, the default policy or the filter (`builder.Services.AddAppAuth()`, #486). Its code counts where the startup code calls it, through as many methods as it takes; a setup method nobody calls counts for nothing. A call through an interface (`module.Register(services)`) is not followed into a referenced project (#491): say `responses.fallbackAuthorization` in `signweave.yaml` there.
- **`RequireAuthorization` on the controllers** applies to every operation, next to its own attributes: with a policy, an operation under a plain `[Authorize]` gets a 403 arm as well. A route group hands it down: `app.MapGroup("api").RequireAuthorization().MapControllers()` is read like the direct call. The startup code is followed from the program on, through your own methods, lambdas, constructors, members and lists: a method may return the group (`app.Api().MapControllers()`), secure it (`group.Secured()`) or map the controllers on it, and an endpoint module may stand behind an interface. Where one of several applies (a condition that depends on a setting, controllers mapped twice), what each of them requires counts. `AllowAnonymous()` on the controllers or on a group takes the requirement away where it always runs; a fallback policy and an action's own `[Authorize]` keep their arms. Controllers mapped on a group that cannot be followed (from an indexer, a LINQ query expression, reflection, the service container or a package) are warning `SW2009`, and so is startup code that is too long or nested too deeply to be followed to its end. A method nobody calls counts for nothing. `RequireAuthorization` on a conventional route (`MapDefaultControllerRoute()`, `MapControllerRoute(…)`) says nothing: it applies to the actions without a route template of their own, and those are not part of a client. A group hands its requirement to every controller there as well.
- **A global `AuthorizeFilter`** (`Filters.Add(new AuthorizeFilter(…))` or `Filters.Add<AuthorizeFilter>()` in the options of `AddControllers`, `AddControllersWithViews`, `AddMvc` or `Configure<MvcOptions>`) applies to every operation, next to its own attributes, as MVC combines them. It is no endpoint metadata, so a fallback policy still applies next to it. Without an argument it requires an authenticated user (the default policy); with a policy's name, or a policy that requires more, it gives 403 as well. A filter in a variable, from a method, of a class derived from `AuthorizeFilter`, or added in a helper that is not followed is warning `SW2009`.
- **`[AllowAnonymous]`** still removes both arms.
- **401 only** when the policy recognisably requires an authenticated user and nothing else: `RequireAuthenticatedUser()` alone, `DefaultPolicy`, `RequireAuthorization()` without arguments. Anything more, also a policy name, gives 401 and 403.
- **Authorization that cannot be read** (a policy built elsewhere, in a variable or a method; a `RequireAuthorization(…)` whose argument is neither the name of a policy nor a policy written there; a filter in a variable or of a derived class; controllers mapped on a route group that cannot be followed while a `RequireAuthorization(…)` on a route group is seen; startup code that is not followed to its end) is warning `SW2009`, and counts as a policy of **unknown content**: every operation it applies to, unless it is `[AllowAnonymous]`, gets a 401 and a 403 arm, with the global bodies where `responses.global` declares them, and is not anonymous, so the TypeScript adapter calls `onUnauthorized` for its 401. It applies where the readable setting would: an unreadable fallback policy to the operations without authorization metadata of their own (one under `[Authorize]` keeps its arms), an unreadable convention or filter to every operation, next to its own `[Authorize]`, which then gets a 403 as well. Controllers mapped on a route group that cannot be followed with **no** `RequireAuthorization(…)` on a route group in sight are warning `SW2009` as well, but nothing is assumed: no authorization is seen, so the operations stay as their attributes make them. Say what it requires in `signweave.yaml`; a key that is present replaces the detection, and the arms are then exactly what it says:

```yaml
responses:
  fallbackAuthorization: authenticated     # none | authenticated (401) | policy (401 and 403)
  controllerAuthorization: policy          # what MapControllers().RequireAuthorization(…) or a global AuthorizeFilter requires
```

## 400 from model validation

A controller with `[ApiController]` answers a request that model binding refuses itself, before the action runs: status 400 with a `ValidationProblemDetails` that names the fields. SignWeave derives that arm for the operations whose request is validated ([ADR 0035](../adr/0035-model-validation-arm.md)):

<!-- illustration: an excerpt of generated types -->
```ts
place(body: PlaceOrderRequest): Promise<ApiResponse<200, Order> | ApiResponseOptionalBody<400, ValidationProblemDetails> | UnexpectedResponse>;
```

In .NET the result has the case `BadRequest(ValidationProblemDetails? Value)`. `body.errors` (`Value.Errors`) has the messages per field.

- **An operation has the arm when its request is validated.** It reads at least one of:
  - a body or a form: malformed JSON is refused, whatever attributes the type has;
  - a query object;
  - a `string` from the query or a header that may not be null and has no default value: the framework requires it and refuses an empty or blank one;
  - anything with a validation attribute (`[Range]`, `[StringLength]`, …) or `[BindRequired]`, wherever it is read from.
- **Not for a value that is only converted from text:** a number, a flag, an enum, a `Guid` or a date in the route or the query, and a `string` of the route. The server answers `GET /orders/abc` for `Get(int id)` with the same 400, but a typed client sends a number there, so a wrong value is a bug of the caller. That 400 is no arm: a result has it in the catch-all arm, and `ok()` and `EnsureSuccess()` throw for it. `responses.invalidModelState: all` makes it an arm as well.
- **Without `[ApiController]`** there is no such response and no arm.
- **The arm adds a `BadRequest` case to the result.** `EnsureSuccess()` throws an `ApiException` for it, like for any arm that is not the success.
- **Another arm for 400 shares the status:**
  - an arm of the action without a body (`BadRequest`): one arm, whose `ValidationProblemDetails` body is optional. With [status code pages that write ProblemDetails](#empty-errors-filled-by-status-code-pages) the empty answer arrives in it as a problem without `errors`, so `errors` of `ValidationProblemDetails` (and of its base) is optional in such a backend ([below](#an-empty-400-next-to-it));
  - an arm of the action with a validation problem (`ValidationProblem`, `[ProducesResponseType<ValidationProblemDetails>(400)]`), or with a `ProblemDetails` the framework stands for (`[ProducesResponseType(400)]` without a type, MVC's `BadRequestResult`): it stays as declared, since it describes the framework's response as well. The 400 without a type of an [API convention](#api-conventions) (`DefaultApiConventions`) is the `ValidationProblemDetails` itself;
  - an arm with a `ProblemDetails` that is declared as such (`BadRequest<ProblemDetails>`, `[ProducesResponseType<ProblemDetails>(400)]`, a global `ProblemDetails` for 400): the server answers with that or with model validation's problem, which the client does not tell apart, so the arm has both, untold, with `SW2038` ([A plain problem or a validation problem](#a-plain-problem-or-a-validation-problem));
  - an arm of the action with another body (`BadRequest<string>`, `[ProducesResponseType(typeof(ErrorInfo), 400)]`), a [global arm](#one-error-body-for-the-whole-api) for 400 of another type, or the two joined: the server answers with any of them, so the arm has each as a form, which a client tells apart where it can ([An arm with several bodies](#an-arm-with-several-bodies)).
- **A `BadRequest()` or a `Problem(statusCode: 400)` in the action's code** gives no arm of its own: its answer, a problem without `errors`, arrives in this arm. Where the action's return statements show it, `errors` is optional ([below](#badrequest-and-problem-of-mvc)).
- **`SuppressModelStateInvalidFilter = true`** is detected wherever `ApiBehaviorOptions` is configured (`ConfigureApiBehaviorOptions`, `Configure<ApiBehaviorOptions>`, `AddOptions<ApiBehaviorOptions>().Configure`, an `IConfigureOptions<ApiBehaviorOptions>` class; with a lambda or a method group): no arm.
- **`InvalidModelStateResponseFactory`** replaces the response with one SignWeave cannot read: no arm is derived, and warning `SW2009` asks for the key below. Declare what the factory writes as a [global arm](#one-error-body-for-the-whole-api). The same warning is reported when the options are configured by code that cannot be read.
- **A bound controller property** (`[FromQuery] public string Tenant { get; set; }` on the controller) is not modelled: the client's methods have no parameter for it, and no arm stands for the 400 it can cause. Warning `SW2022` names each one.

```yaml
responses:
  invalidModelState: validation     # validation (default) | all | none; replaces the detection
```

| Value | Which operations have the arm |
|---|---|
| `validation` | Those whose request is validated, as above. The default when the backend keeps the framework's response. |
| `all` | Every operation the framework can answer with its 400: also those that only convert a value from text, and a required `string` of the route. Not a route value behind a constraint of its own type (`{id:int}` for an `int`), where another text is a 404. |
| `none` | None: the response is turned off, or a factory of the backend's own writes something else. |

### An empty 400 next to it

With status code pages that write ProblemDetails (`AddProblemDetails()` and `UseStatusCodePages()`, or `responses.emptyErrorBody: problemDetails`), the empty 400 of an action fills with a `ProblemDetails` without `errors`; model validation's 400 has them. Measured with ASP.NET Core 10 (`EmptyBadRequestErrorsTests`), for `Results<Ok<Lantern>, BadRequest> Add(Lantern lantern)` under `[ApiController]`:

| Set-up | `TypedResults.BadRequest()` | Model validation's 400 |
|---|---|---|
| both calls | `application/problem+json`, `title: "Bad Request"`, **no `errors`** | `ValidationProblemDetails` with `errors` |
| `UseStatusCodePages()` alone | `text/plain` | the same |
| `AddProblemDetails()` alone, neither | no body | the same |

Both arrive in the one 400 arm, typed `ValidationProblemDetails`, optional. Where an operation has that arm (an empty `BadRequest` of `HttpResults` in its return type, also as a member of `Results<…>` or in a `Task`, next to model validation's 400) and the pages write ProblemDetails, the member `errors` is optional, on `HttpValidationProblemDetails`, where it is declared, and so on `ValidationProblemDetails`, which derives from it, for every use of both types in that client: `errors?: { [key: string]: string[] }` in TypeScript, `IReadOnlyDictionary<string, string[]>? Errors` in .NET. The arm stays as it is, and nothing warns: the client reads both answers, and the title tells them apart.

- **Without both calls** the empty answer has no body or plain text, which the arm does not read: `errors` stays required.
- **`SuppressModelStateInvalidFilter`, a factory of the backend's own, no `[ApiController]`:** no validation arm, so nothing changes.
- **One member for both types,** as [below](#validation-problems-under-addproblemdetails): the hierarchy of the framework stays, and code that treats a `ValidationProblemDetails` as an `HttpValidationProblemDetails` keeps working.
- **`BadRequestResult` as the return type** has the arm `ProblemDetails`, which covers both answers.
- **An annotation of `ValidationProblemDetails` or `HttpValidationProblemDetails`** for 400 next to the empty `BadRequest` is a body of the action: the pages' problem is a form of its own next to it, which cannot be told apart from it, so the arm has both, untold, with `SW2038` ([A plain problem or a validation problem](#a-plain-problem-or-a-validation-problem)). Nothing arrives under a required `errors` there, and this rule leaves the member as it is.

#### `BadRequest()` and `Problem()` of MVC

An action under `[ApiController]` that returns an `IActionResult`, an `ActionResult` or an `ActionResult<T>` and answers `BadRequest()` has that answer written by MVC's client error mapping, in every set-up: a `ProblemDetails` without `errors`. `Problem(statusCode: 400)` writes its own problem, without `errors` as well, whatever the set-up. Measured with ASP.NET Core 10 (`MvcBadRequestErrorsTests`), for `ActionResult<Lantern> Add(Lantern lantern)`:

| Set-up | `return BadRequest();` | `return Problem(statusCode: 400, title: "Taken");` | Model validation's 400 |
|---|---|---|---|
| neither call, `AddProblemDetails()` (before or after `AddControllers()`), `UseStatusCodePages()`, both | `application/problem+json`, `title: "Bad Request"`, **no `errors`** | `application/problem+json`, `title: "Taken"`, **no `errors`** | `ValidationProblemDetails` with `errors` |
| a `ClientErrorMapping[400]` of your own | the same, with its `title` and `type` | the same (its `type`; its `title` where the call names none) | the same, with its `type` |
| `SuppressMapClientErrors = true` | no body; `text/plain` with `UseStatusCodePages()` alone; filled as above where `AddProblemDetails()` comes before `AddControllers()` and the pages run | the same as above | the same |

The return type says nothing about the 400, so the arm is model validation's, `ValidationProblemDetails`, and the answer arrives in it. So it does where an annotation on the action or its controller, an API convention or a global declaration types the 400 as the framework's `ValidationProblemDetails` or `HttpValidationProblemDetails` (`[ProducesResponseType<ValidationProblemDetails>(400)]`): the server writes the same, whatever the annotation says. Where a return statement of the action itself answers one of these, the member `errors` is optional, as above: one flag for the client, on `HttpValidationProblemDetails`, whatever the set-up. The arm stays as it is, and nothing warns. Read are `BadRequest()` without a value, `StatusCode(400)`, `new BadRequestResult()`, `new StatusCodeResult(400)`, and `Problem(…)` of `ControllerBase` whose status is the constant 400 (`statusCode: 400`, `StatusCodes.Status400BadRequest`, named or by position), also in a branch of a conditional or a `switch` expression and in an `async` action.

- **What is not read:** such a call in a helper method, a local function, a lambda or a filter, one stored in a variable first, and a `Problem(…)` whose status is no constant. Such an action keeps `errors` required, and the answer arrives without them. `Problem()` without a status answers 500.
- **With a value** (`BadRequest(denial)`, `BadRequest(ModelState)`, `StatusCode(400, denial)`) the answer is that value, not a problem without `errors`.
- **Next to a body of the backend's own** for 400 (`[ProducesResponseType<Denial>(400)]`), the arm has both forms, told apart by `errors`, which model validation writes. The problem without them is neither form: it arrives in the catch-all arm, as it did before. Such an operation does not make the member optional.
- **`[ProducesResponseType(400)]`** without a type gives the arm `ProblemDetails`, which covers both answers.
- **`SuppressMapClientErrors`** is not read: the arm is the same, with its body optional, so the empty answer arrives in it without one.
- **`SuppressModelStateInvalidFilter`, a factory of the backend's own, no `[ApiController]`:** no validation arm, so nothing changes.
- **`NotFound()`, `Conflict()`, `Unauthorized()`** and the other empty client errors of MVC are written by the mapping as a `ProblemDetails` too. In the code of an untyped result they give no arm: they arrive in the catch-all arm, with their text and JSON. Declare them (`[ProducesResponseType(404)]`) for an arm `ProblemDetails`.

## Error bodies (`ProblemDetails`)

ASP.NET Core's RFC 9457 error body is available in every generated client, even though it is a framework type. It appears as soon as an endpoint references it, and include/exclude rules don't apply to it:

<!-- snippet: tests/SignWeave.Docs.Tests/Backend/Notebook.cs#notes-actions -->
```csharp
[HttpGet("{id:int}")]
public Results<Ok<Note>, NotFound<ProblemDetails>> Get(int id)
    => notes.Get(id) is { } note
        ? TypedResults.Ok(note)
        : TypedResults.NotFound(new ProblemDetails { Title = $"There is no note {id}." });

[HttpPost]
public async Task<Results<Created<Note>, ValidationProblem>> Create(NoteDraft draft)
{
    if (string.IsNullOrWhiteSpace(draft.Title))
        return TypedResults.ValidationProblem(new Dictionary<string, string[]> { ["title"] = ["A note needs a title."] });

    var note = notes.Add(draft);
    await hub.Clients.All.NoteChanged(note);
    return TypedResults.Created($"/notes/{note.Id}", note);
}
```

- **Standard members:** `type`, `title`, `status`, `detail` and `instance` are optional. Their wire names are fixed lowercase, independent of your naming policy.
- **Extension members:** these (e.g. `traceId`) are written next to the standard members. TypeScript exposes them through an index signature (`[key: string]: unknown`). In .NET they land in `Extensions` (a `[JsonExtensionData]` dictionary of `JsonElement`).
- **`ValidationProblem`:** maps to a 400 whose body is `HttpValidationProblemDetails`, adding a required `errors: { [field]: string[] }`; optional in a backend that calls `AddProblemDetails()` ([below](#validation-problems-under-addproblemdetails)). MVC's `ValidationProblemDetails` is available under that name too.
- **Your own subclasses:** a type like `class OutOfStockProblem : ProblemDetails` inherits the standard members in the client. Its own members are optional where the action may hand it to the problem writer in a backend that calls `AddProblemDetails()` ([below](#problem-subclasses-through-the-problem-writer)).
- **`ProblemHttpResult`** (`TypedResults.Problem(...)`): its status code is only known at runtime, so it can't be part of the typed result. Prefer status-typed results such as `NotFound<ProblemDetails>` whenever the status is fixed. Otherwise declare the statuses with `[ProducesResponseType<ProblemDetails>(404)]` (see below). Without either, generation warns, and those responses arrive in the catch-all arm.
- **`JsonHttpResult<T>`** (`TypedResults.Json(value, statusCode: …)`): the same holds. It is not read as a 200 response. Name the type in an annotation, `[ProducesResponseType<LoginProblem>(401)]`, and it is the body of that status; without one, generation warns (`SW2001`). For a plain 200 return `Ok<T>`.

The body of an error arm is optional (ADR 0027), because a proxy or CDN in front of the backend can answer the same status with plain text, HTML or nothing. That is why the examples at the top of this page read `result.body?.title` and `notFound.Value?.Title`.

The clients parse an error body only when the response's content type is JSON (`application/json`, `application/problem+json`, …) or absent, and they never throw for a declared error status. An error body declared as a `string` is the response's text, or a JSON string ([above](#a-string-response)). 2xx arms keep their required body.

### Validation problems under `AddProblemDetails()`

Where the backend calls `AddProblemDetails()` after `AddControllers()`, ASP.NET Core writes the `ValidationProblem` of `HttpResults` that a controller action returns through MVC's problem writer, as a plain `ProblemDetails`: `type`, `title`, `status`, `traceId` and the extensions arrive, `errors` does not. Outside `[ApiController]` nothing writes it: the 400 arrives without a body. Measured with ASP.NET Core 10 (`ValidationProblemErrorsTests`):

| What answers | Without `AddProblemDetails()` | With it |
|---|---|---|
| `TypedResults.ValidationProblem(…)` of an action under `[ApiController]`, as the return type or in `Results<…>`, also in a `Task` | `errors` | **no `errors`** |
| the same of a controller without `[ApiController]` | `errors` | **no body** |
| `Results.ValidationProblem(…)` of an action returning `IResult` | `errors` | **no `errors`** |
| `ValidationProblem(ModelState)` of `ControllerBase`, the automatic 400 of `[ApiController]` | `errors` | `errors` |
| `BadRequest<HttpValidationProblemDetails>` (written as `application/json`) | `errors` | `errors` |
| `TypedResults.ValidationProblem(…)` of a minimal API endpoint | `errors` | `errors` |

Status code pages, `CustomizeProblemDetails` and a call in a helper of the backend's own change nothing of it. A writer of the backend's own registered ahead of MVC's (`IProblemDetailsWriter`), or `AddProblemDetails()` before `AddControllers()`, which registers MVC's writer second, lets `errors` arrive.

SignWeave finds the call anywhere in the source. Unless it reads that `AddProblemDetails()` comes before `AddControllers()` ([the order of the calls](#the-order-of-addproblemdetails-and-addcontrollers)), when an operation returns the typed `ValidationProblem` (the return type, a member of `Results<…>` at any depth, also in a `Task` or a `ValueTask`), the member `errors` of `HttpValidationProblemDetails` is optional, for every operation of that client, and warning `SW2029` names each such operation. `ValidationProblemDetails` derives from it as in the framework, so its `errors` is optional as well:

<!-- illustration: an excerpt of generated types -->
```ts
export interface HttpValidationProblemDetails {
    // type, title, status, detail, instance, as in ProblemDetails
    errors?: { [key: string]: string[] };
    [key: string]: unknown;
}
```

In .NET it is `HttpValidationProblemDetails(…, IReadOnlyDictionary<string, string[]>? Errors)`, and `ValidationProblemDetails(…, IReadOnlyDictionary<string, string[]>? Errors) : HttpValidationProblemDetails(…)`. Read it with a check: `result.body?.errors?.title`, `problem.Errors?["title"]`. The member is absent where it is missing, never `null`: TypeScript has no `| null` for it.

- **Optional, also where it arrives:** a hub or another operation that uses either type gets it optional as well, and so does MVC's `ValidationProblemDetails`, which the automatic 400 and `ValidationProblem(ModelState)` send with it. Minimal API endpoints are not read ([features](../features.md)); one that answers with the type would keep its `errors`, but the type is shared.
- **The order of the calls is read where the first of them on `Services` of the builder that the source creates has only the shared framework before it, in the method that creates the builder or in an extension method of the source it calls, or where `responses.problemDetailsOrder` says it** ([below](#the-order-of-addproblemdetails-and-addcontrollers)): where `AddProblemDetails()` is read to come first, the errors arrive, the member stays required and nothing warns; next to an empty `BadRequest` with status code pages the arm is then [a plain problem or a validation problem](#a-plain-problem-or-a-validation-problem), as without `AddProblemDetails()`. Where the order is not read and `AddProblemDetails()` does come first, the errors arrive, the member is optional all the same, and `SW2029` is reported; set `responses.problemDetailsOrder: beforeControllers`, or accept it in a baseline.
- **Next to an empty `BadRequest`** with status code pages (`Results<Ok<Lantern>, BadRequest, ValidationProblem>`), unless `AddProblemDetails()` is read to come first: both answers arrive without `errors`, so the arm is `HttpValidationProblemDetails` alone, optional, without `SW2004` ([below](#empty-errors-filled-by-status-code-pages)).
- **Next to another body of the status** (`responses.global`, an annotation), the forms stay: where the answer is written with `errors`, the member tells it apart, although the type has it optional. That is a validation problem the action writes as its value (`BadRequest<HttpValidationProblemDetails>`, a subclass of your own) and the one of model validation. The typed `ValidationProblem` is told apart by its content type. Not told apart: the typed `ValidationProblem` with `[ProducesResponseType<HttpValidationProblemDetails>(400)]` as well; the annotation's declaration says nothing about the content type, the answer may lack `errors`, and the arm is a union with `SW2004`. Drop the annotation, which the return type already says. Where the other body is the framework's plain `ProblemDetails`, the client does not tell the two apart either: they are [a plain problem or a validation problem](#a-plain-problem-or-a-validation-problem), with `SW2038`.
- **Each client by its own operations:** an action [excluded](configuration.md#filters-include-and-exclude) for one target makes the member optional only in the clients that have it.
- **Backends without `AddProblemDetails()`,** and those whose actions do not return the typed `ValidationProblem`, keep `errors` required, unless an empty 400 next to model validation's makes it optional ([above](#an-empty-400-next-to-it)), or a `BadRequest()` of MVC ([above](#badrequest-and-problem-of-mvc)).
- **To have the errors on the wire,** an action can return `ValidationProblem(ModelState)` of `ControllerBase` after `ModelState.AddModelError(…)`. The client works either way, also with the 400 without a body.
- `Results.ValidationProblem(…)` returned as `IResult` loses its `errors` too, but the return type does not say what the action answers: it is typed by an annotation, if at all, and not part of this rule.
- A problem of the backend's own type returned through `TypedResults.Problem(…)` loses the members of its own type the same way, and a validation problem handed to it (`TypedResults.Problem(new HttpValidationProblemDetails(errors))`) its `errors` ([below](#problem-subclasses-through-the-problem-writer)).

### Problem subclasses through the problem writer

The same writer drops the members of a `ProblemDetails` subclass of your own: where the backend calls `AddProblemDetails()` after `AddControllers()`, a problem a controller action hands to the problem writer (`TypedResults.Problem(problem)`, `Results.Problem(problem)`) arrives as a plain `ProblemDetails`. `type`, `title`, `status`, `detail`, `instance`, `traceId` and the extensions arrive, the members of the subclass do not, nor the discriminator of a polymorphic one, nor the `errors` of a validation problem. Measured with ASP.NET Core 10 for `class FlavorProblem : ProblemDetails { required string Flavor; int? Heat }` (`ProblemSubclassMembersTests`):

| What answers | Without `AddProblemDetails()` | With it |
|---|---|---|
| `TypedResults.Problem(problem)` of an action under `[ApiController]`, returning `ProblemHttpResult`, `Results<…, ProblemHttpResult>` or `IResult`; `Results.Problem(problem)` | `flavor`, `heat` | **no `flavor`, no `heat`** |
| the same of a controller without `[ApiController]` | `flavor`, `heat` | **no body** |
| the same with a subclass of `HttpValidationProblemDetails` | its members and `errors` | **neither** |
| the same with the framework's `HttpValidationProblemDetails` or `ValidationProblemDetails` | `errors` | **no `errors`** |
| the same with a polymorphic subclass (`[JsonDerivedType]`), an object of a derived type | `$type` and the derived type's members | **no `$type`, none of the members**; registered before `AddControllers()`, the members but no `$type` |
| `Conflict(problem)`, `StatusCode(409, problem)`, an `ObjectResult` of MVC | `flavor`, `heat` | `flavor`, `heat` |
| `TypedResults.Conflict(problem)`, `TypedResults.Json(problem, statusCode: 409)` (written as `application/json`) | `flavor`, `heat` | `flavor`, `heat` |
| entries of `problem.Extensions`, and `TypedResults.Problem(…)` or `Problem(…)` of `ControllerBase` with `extensions` | the extensions | the extensions (without `[ApiController]` not those of `TypedResults.Problem(…)` and `Results.Problem(…)`: no body arrives there) |

The problem writer writes `application/problem+json` in every set-up. Status code pages and a call in a helper of the backend's own change nothing of it. Registered before `AddControllers()`, `AddProblemDetails()` puts MVC's writer second, and the members arrive, unless a request's `Accept` header is one the service's own writer declines (`text/plain`); neither client sends such a header. The service's own writer writes the object as its own type, so a polymorphic problem arrives with the derived type's members but without its discriminator there as well.

SignWeave finds the call anywhere in the source. Unless it reads that `AddProblemDetails()` comes before `AddControllers()` ([the order of the calls](#the-order-of-addproblemdetails-and-addcontrollers)), where an arm of an operation has a subclass of your own, or the framework's `HttpValidationProblemDetails` or `ValidationProblemDetails`, and the operation can answer through the problem writer, warning `SW2037` names the operation, and the client has as optional, for every use of the type in that client:

- the members the subclass and its bases declare beyond the framework's problem types, and for a polymorphic subclass those of every type it lists;
- `errors` of the validation problems, `HttpValidationProblemDetails` and `ValidationProblemDetails`, which derives from it, where the arm is one of them or a subclass of `HttpValidationProblemDetails` ([above](#validation-problems-under-addproblemdetails)).

The arm of the typed `ValidationProblem`, for which `SW2029` speaks, does not count. Nor does the arm of model validation (ADR 0035), a `ValidationProblemDetails` for status 400, which MVC writes with its `errors`, where only model validation answers it. It counts where the action may answer a validation problem of its own there as well (#367): an annotation on the action or its controller, or its return type, declares the framework's validation problem for 400 (`[ProducesResponseType<HttpValidationProblemDetails>(400)]` with `Results<Created<Crate>, ProblemHttpResult>`, also where a helper returns the `ProblemHttpResult`), or a return statement hands the problem writer a validation problem (`TypedResults.Problem(new HttpValidationProblemDetails(errors) { Status = 400 })`). A problem of a base type there (`Results.Problem(new ProblemDetails { Status = 400 })`), an API convention and `ProblemHttpResult` alone in the return type leave model validation's arm as it is. The operation can answer through the problem writer where:

- **its return type has `ProblemHttpResult`** (itself, a member of `Results<…>` at any depth, also in a `Task` or a `ValueTask`). The return type says nothing of the problem or its status, so every such arm counts: one an annotation declares (`[ProducesResponseType<FlavorProblem>(409)]`), a convention, a global declaration, or another member of `Results<…>` (`Conflict<FlavorProblem>` next to `ProblemHttpResult`).
- **a return statement of the action calls `TypedResults.Problem(problem)` or `Results.Problem(problem)`** (an action returning `IResult`): the arms whose type is the problem's static type, a base of it or derived from it. A `ProblemDetails` may be any subclass. The status of such a call is the problem's `Status`, which the call does not show (it is mostly built elsewhere), so it is not matched to the arm's. As for the other rules that read return statements, a helper, a local function or a lambda is not read: for an action that returns `Answer()`, which calls the problem writer, the client keeps the members required, although they do not arrive, and gets no `SW2037`. Declare `ProblemHttpResult` in the return type, or call the problem writer in the action itself.

The arm keeps its type; nothing else changes:

<!-- illustration: an excerpt of generated types -->
```ts
export interface FlavorProblem {
    // type, title, status, detail, instance, as in ProblemDetails
    flavor?: string;
    heat?: number | null;
    [key: string]: unknown;
}
```

In .NET it is `FlavorProblem(…, string? Flavor, int? Heat) : ProblemDetails(…)`; a value type is nullable as well (`int? Scoville`), so a missing member is told from a `0`. Read it with a check: `result.body?.flavor ?? "unknown"`, `problem.Flavor ?? "unknown"`. A missing member is absent, never `null`: TypeScript has no `| null` for a member that is not nullable.

- **Optional, also where it arrives:** a hub method, or another operation that writes the problem as it is, gets the type with the optional members, and so does a type derived from it that is used elsewhere only, a success body `Receipt : FlavorProblem` among them: it has the members it inherits optional, its own as they are.
- **Told apart by the content type:** the problem writer writes `application/problem+json`, so where the arm of the problem writer has the problem next to a body the action writes as JSON (`[ProducesResponseType<FlavorProblem>(409), ProducesResponseType<Lamp>(409)]` with `Results<Ok<Lantern>, ProblemHttpResult, Conflict<Lamp>>`), the content type tells them apart ([an arm with several bodies](#an-arm-with-several-bodies)), and both stay typed, in every set-up. That needs the return type to have `ProblemHttpResult` and no other result that writes the problem's type, a base of it or a type derived from it (`Conflict<FlavorProblem>`). Where the content type does not separate them, two problems in one arm, the problem also in another result of the return type, or an action returning `IResult`, whose code may write the problem as JSON as well, the arm is a union with `SW2004`. Where another operation writes the problem with its members next to another body of the status, the members still tell the bodies apart there.
- **A polymorphic subclass** keeps its union, and the members of every variant are optional. Without a discriminator no branch of the union matches in TypeScript: narrow on a member instead, or read the shared members. The .NET client reads such an answer as the base type, with the members it has.
- **A request keeps what the server demands:** where the type is also a request body, the TypeScript client sends its own request shape (`FlavorProblemInput`), in which a `required` member stays required. The .NET client has one record for both: the parameter is `string? Flavor` there as well, and a `null` there is not sent (`[JsonIgnore(Condition = WhenWritingNull)]`, wherever the parameter is), so the server applies its default to a member it does not demand, and refuses a request without one it demands, as before.
- **A member an ignore condition leaves out** (`[JsonIgnore(Condition = …)]`, `DefaultIgnoreCondition`) is optional already, and keeps its type: a value type left out when it is the default stays one in .NET. A member the serializer never writes (`[JsonIgnore]`) is none.
- **A subclass of `HttpValidationProblemDetails`** loses its `errors` as well: `errors` of the client's validation problems, `HttpValidationProblemDetails` and `ValidationProblemDetails`, is optional, as for `SW2029` ([above](#validation-problems-under-addproblemdetails)).
- **`errors` is optional in model validation's arm as well.** `HttpValidationProblemDetails` and `ValidationProblemDetails` are one declaration each in the client, so where one action hands the problem writer a validation problem, `errors` is optional wherever either type is used: in the 400 of model validation of every other action too. That 400 arrives with its `errors`: measured with ASP.NET Core 10 (10.0.15), `AddProblemDetails()` after `AddControllers()`, a body that fails model validation is answered with `errors`, also at the action that returns `TypedResults.Problem(new HttpValidationProblemDetails(errors) { Status = 400 })`, whose own problem arrives without them. Check it all the same, or narrow where you read it: `result.body?.errors ?? {}` or `if (result.body?.errors)` in TypeScript, `if (problem.Errors is { } errors)` in .NET.
- **The order of the calls is read where the first of them on `Services` of the builder that the source creates has only the shared framework before it, in the method that creates the builder or in an extension method of the source it calls, or where `responses.problemDetailsOrder` says it** ([below](#the-order-of-addproblemdetails-and-addcontrollers)): where `AddProblemDetails()` is read to come first, the members and `errors` arrive and stay as declared, and nothing warns, except for a polymorphic problem, which arrives without its discriminator in either order and stays as described here, with `SW2037`. Where the order is not read and `AddProblemDetails()` does come first, the members arrive, they are optional all the same, and `SW2037` is reported; set `responses.problemDetailsOrder: beforeControllers`, or accept it in a baseline.
- **Values in `Extensions` through a helper of your own:** where an arm still declares the subclass and the action hands the problem writer a plain `ProblemDetails` whose `Extensions` a helper fills, the members arrive (as extensions), but the declared type is what is read: the warning stays; accept it in a baseline.
- **Each client by its own operations:** an action [excluded](configuration.md#filters-include-and-exclude) for one target makes the members optional only in the clients that have it.
- **Backends without `AddProblemDetails()`** keep the members as they are, and so do operations that write the problem as it is or answer with `Problem(…)` of `ControllerBase` or a `TypedResults.Problem` overload without an object (a plain `ProblemDetails`), where no operation has the type in an arm of the problem writer: the type is one for the whole client.
- **To have the members on the wire,** return the problem with a result that writes it as it is (`TypedResults.Conflict(problem)`, `Conflict(problem)` of `ControllerBase`, an `ObjectResult`). Under `[ApiController]` the values can also go into `Extensions`, which arrive in every set-up; without it the problem writer writes no body at all. The client works either way, also with the answer without a body.

### The order of `AddProblemDetails()` and `AddControllers()`

`AddProblemDetails()` registers the service's own problem writer, `AddControllers()` and its siblings (`AddControllersWithViews()`, `AddMvc()`, `AddMvcCore()`, `AddRazorPages()`) register MVC's, each once, and the first registered writes a problem that a controller action hands to the problem writer. Measured with ASP.NET Core 10 (`ProblemDetailsOrderTests`), the backend making every call itself:

| Set-up | Subclass members, `errors` (also at 400 and of the typed `ValidationProblem`) | A polymorphic problem | Without `[ApiController]` | Model validation's 400 |
|---|---|---|---|---|
| `AddControllers()` (or a sibling) first, then `AddProblemDetails()`; separate or chained (`AddControllers().Services.AddProblemDetails()`) | **dropped** | **no `$type`, none of the members** | **no body** | `errors` |
| `AddProblemDetails()` first, then `AddControllers()` (or a sibling); separate or chained (`AddProblemDetails().AddControllers()`), with or without `CustomizeProblemDetails`, or a second `AddProblemDetails()` after | arrive | the members, **no `$type`** | the problem, with its members | `errors` |
| an `IProblemDetailsWriter` of the backend's own registered before both | what it writes | what it writes | what it writes | `errors` |
| the same registered after both, or between them | as the order of the two calls | | | |

The same holds after the calls a Program.cs typically has before them (`AddCors`, `AddAuthentication().AddCookie()`, `AddAuthorization`, `AddHttpContextAccessor`, `AddSignalR`, `Configure<T>`, `AddScoped<IFoo, Foo>()`). Of the shared framework's extension methods on `IServiceCollection`, only those six calls register a problem writer (243 of them called, 95 generic ones among them); `WebApplication.CreateBuilder()`, `CreateSlimBuilder()` and `CreateEmptyBuilder()` register none. Under "`AddProblemDetails()` first" the problem is written with the JSON options of HTTP (`ConfigureHttpJsonOptions`), not with MVC's (`AddJsonOptions`); where the two differ, `SW1002` already warns for the operation.

A client that requires a member the server drops breaks, so SignWeave reads "`AddProblemDetails()` first" only where it sees everything that could register a writer before it. Otherwise it keeps to "after", in which the client works whatever the order is. Where the source does not show the order, [a key](#saying-the-order-in-signweaveyaml) says it.

**What is read** (`ProblemWriterOrderDetector`): in this order, the first rule that decides wins.

1. **Nothing in the source registers or implements a writer or a problem details service** (#382), wherever it stands, before or after the calls: no type of the source implements `IProblemDetailsWriter` or `IProblemDetailsService` (also through a base of a package or an interface of its own), and neither is named as a type where it can be registered: in `typeof(…)`, or as a type argument of a call or of an object that is created, such as `AddSingleton<IProblemDetailsWriter, …>()`, `TryAddEnumerable(ServiceDescriptor.Singleton<IProblemDetailsWriter, …>())`, `Replace(…)`, `new ServiceDescriptor(typeof(IProblemDetailsWriter), …)` or Scrutor's `Decorate<IProblemDetailsService>()`, also under an alias (`using Writer = …`) or with the type argument inferred (`AddSingleton(sp => (IProblemDetailsWriter)…)`). **Using the service is fine:** a middleware or an endpoint that takes `IProblemDetailsService`, a constructor dependency, a field, a property, a cast, `IEnumerable<IProblemDetailsWriter>`, `GetRequiredService<IProblemDetailsService>()` or `GetService(typeof(…))`, and a method of the base library (`OfType<IProblemDetailsWriter>()`, `new List<IProblemDetailsWriter>()`). Nor does the source put a descriptor whose service type it does not show before the framework's writers, in place of one, or take one away: `Insert`, the indexer, `Remove`, `RemoveAt` and `Clear` of the collection, `Replace` and `RemoveAll` with a descriptor or a `Type` from elsewhere (`builder.Services.Insert(0, Library.WriterDescriptor())`); with `ServiceDescriptor.Singleton<IFoo, Foo>()` or `typeof(IFoo)` where it stands, for another service, they are fine. Measured with ASP.NET Core 10, and tested at a real host (`ProblemWriterOrderRoundTripTests`): with `AddProblemDetails()` first, a middleware that writes its refusals through the service leaves the members arriving; a writer registered before the calls (`AddSingleton`, `TryAddEnumerable`), or inserted at the front after them (`Insert(0, …)`, also with a descriptor whose type the call does not show), or the service replaced (`Replace`), writes every problem itself. A writer added after them is never asked (measured once, not a test). Every call of `AddProblemDetails()`, `AddControllers()` or a sibling in the source is the framework's method, and the source declares no hosting startup (`[assembly: HostingStartup(…)]`) where it creates a host that runs one: `WebApplication.CreateBuilder()` runs it before the statements after it, and one that calls `AddControllers()` puts MVC's writer first; `CreateSlimBuilder()` and `CreateEmptyBuilder()` do not run it, so with only those it is no obstacle (measured once with ASP.NET Core 10, not a test).
2. **From the builder on** (#383): where the source creates one host, `var builder = WebApplication.CreateBuilder(…)` (or `CreateSlimBuilder(…)`, `CreateEmptyBuilder(…)`) as a local of a method body or of the top-level statements (also in a `try` block that is a statement of one, whose catches have no `when` filter, as in a bootstrap of logging) that is never assigned again, and no other (`WebApplication.Create()`, `Host.…`, `WebHost.…`, `new HostBuilder()`, `new WebHostBuilder()`, `new HostApplicationBuilder()`, `new ServiceCollection()`, a second builder), the statements after it are read in order until the first call of `AddProblemDetails()` or of `AddControllers()` or a sibling on `builder.Services`, itself or in a chain of calls. That call decides: `AddProblemDetails()` is "`AddProblemDetails()` first", wherever MVC is registered after it, in a branch, in another method or in a package; MVC is "MVC first". A declaration of more than one variable that holds the deciding call (`object a = …, b = builder.Services.AddProblemDetails();`) is not read. **Before the builder is created**, in its body and before the `try` it is in, only declarations of simple values are read (`const string Name = "kiosk";`, `var port = 5000;`): any other statement, a call (`Environment.SetEnvironmentVariable("ASPNETCORE_HOSTINGSTARTUPASSEMBLIES", …)`, a logger of a package such as Serilog's `Log.Logger = new LoggerConfiguration()…`) or a declaration of anything else (`var options = new WebApplicationOptions { … }`), can set what `CreateBuilder()` reads, so the order is not read. Each statement after the builder and before the deciding call must be understood:
   - **only statements of these kinds:** a call on the builder or on what it has (`builder.Services`, `builder.Configuration`, `builder.Environment`, `builder.Logging`, `builder.Host`, `builder.WebHost`), itself or in a chain of calls (`builder.Services.AddCors(…)`, `builder.Host.ConfigureHostOptions(…)`), or an assignment to a member of it (`builder.Configuration["Kiosk:Name"] = "kiosk"`); a declaration of a simple value (a constant, a string, a number, a `bool`, an enum, or a lambda that is not called: `var port = builder.Configuration.GetValue<int>("Port")`, also with `?? throw new …`); a `throw` (`if (port == 0) throw new InvalidOperationException(…);`), which registers nothing; and an `if` of such statements. A loop, a `try`, a `using`, a `switch`, a conditional expression (`? :`), a call on anything else (`Console.WriteLine(…)`, `Activator.CreateInstance(…)`) and a declaration of anything else (`var configuration = builder.Configuration`) are not read there, and the message says so.
   - **an `if` with an `else` that decides in every branch** (#396): where the deciding call is inside an `if`, the `if` is read only where it ends in a plain `else` (also a chain `if … else if … else`) and every branch decides the order by itself: read as the statements after the builder are, each branch reaches a call of `AddProblemDetails()` or of MVC on `builder.Services`, itself or through an extension method of the source as above, with only statements of the kinds read before it in that branch; a branch that throws (`else throw new InvalidOperationException(…)`) ends the process and does not count only where nothing but statements of the kinds read comes before its `throw`, with no obstacle and nothing handed on or built (`builder.Build()`), where the `if` is in no `try` with a `catch` (at any level of its method or of the top-level statements), and where it is not in an extension method, whose caller can catch it; otherwise the `if` is not read, and the obstacle before the `throw`, the `catch` or the helper is named. The conditions must be understood by the same rules (`builder.Environment.IsDevelopment()`, a `bool` declared before). Where every branch decides alike, that is the order, and what comes after the `if` does not matter; where they differ, the order is not read, and the message names what each branch decides (`the branches of if (isTool) decide the order differently (if: AddProblemDetails() first; else: MVC first)`). Not read: an `if` without a final `else` that holds the deciding call (the path without it decides nothing there), an `if` with a branch that does not reach a deciding call, returns, or has an obstacle, also before a `throw` (that obstacle is named), a `switch` and a conditional expression. Where a branch has an obstacle of its own, that obstacle is named, not a difference between the branches; a difference is named between branches without one. The same holds in an extension method that is followed.

     <!-- illustration: an if with an else that decides alike in every branch -->
     ```csharp
     var builder = WebApplication.CreateBuilder(args);
     var isTool = Assembly.GetEntryAssembly()?.GetName().Name == "Kiosk.Tool";
     if (isTool)
     {
         builder.Services.AddKioskApi();   // AddProblemDetails(), then AddControllers()
     }
     else
     {
         builder.Services.AddKioskApi();   // read: AddProblemDetails() first in every branch
         builder.Services.AddCors();
     }
     ```
   - **the builder and its services are not handed on:** `builder`, `builder.Services` or a builder of the host or of MVC as an argument, an element of a list, or into a variable (`Activator.CreateInstance(typeof(Modules), builder.Services)`, `new List<IServiceCollection> { builder.Services }.ForEach(…)`, `var services = builder.Services`) can have anything registered on it; only as the receiver of the next call of a chain is it fine. An extension method of the source it is handed to is read instead (below).
   - **everything is the shared framework's** (`Microsoft.NETCore.App`, `Microsoft.AspNetCore.App`: an assembly read from a folder of that name, as a runtime or a targeting pack): every method it calls, constructor it calls and member it reads. A method of the backend's own, of a project, or of a NuGet package is not understood, Microsoft's own packages included (`AddDbContext()` of Entity Framework Core, `AddOpenApi()` of `Microsoft.AspNetCore.OpenApi`, an assembly scan such as Scrutor's `Scan()`), nor is a delegate, a local function or `dynamic`. In a lambda (the options of a framework call, a factory), creating an object and reading a member of any assembly is fine; a call must still be the framework's.
   - **nothing runs code the source does not show:** reflection (`System.Reflection`: `GetTypes()`, `GetMethod(…)`, `MethodInfo.Invoke(…)`, `Assembly.Load…`), every method of `System.Type` (`Type.GetType("…")`, `InvokeMember`), `Activator`, `AppDomain`, `AssemblyLoadContext`, `Delegate.DynamicInvoke`, `RuntimeHelpers.RunClassConstructor` and expression trees (`System.Linq.Expressions`) are not understood, in a lambda as well: they are the shared framework's, but run code of any assembly, which can register MVC first. **Reflection that only reads a name** is understood where its result is a simple value (#396): `Assembly.GetEntryAssembly()`, `Assembly.GetExecutingAssembly()` and `typeof(X).Assembly`, and on them, also through `?.`, `GetName()`, `FullName` and `Location`, and `Name` and `FullName` of the `AssemblyName`, where the chain ends in a string (`var isTool = Assembly.GetEntryAssembly()?.GetName().Name == "Kiosk.Tool";`, `string.Equals(…)`, `…Name.StartsWith("Kiosk")`). An assembly or its name as a value of its own (`var assembly = Assembly.GetEntryAssembly();`, an argument of a method) and every other member of reflection (`GetTypes()`, `GetType("…")`, `GetCustomAttributes(…)`, `CreateInstance(…)`, `Assembly.Load…`, `GetName(true)`) stay not understood.
   - **nothing registers an arbitrary service:** not the calls that register a writer, nor the primitives of dependency injection, `Add` and `Insert` of the collection (`builder.Services.Add(descriptor)`), the methods of `ServiceCollectionDescriptorExtensions` that take a descriptor or a `Type` (`TryAdd(descriptor)`, `TryAddEnumerable`, `Replace`, `RemoveAll(typeof(…))`), and the overloads of `AddSingleton`, `AddScoped` and `AddTransient` that take a `Type`. Their generic forms (`AddScoped<IFoo, Foo>()`, `AddSingleton<IFoo>(sp => …)`, `TryAddSingleton<KioskOptions>()`, `RemoveAll<IFoo>()`) are fine where the service type is not `IProblemDetailsWriter` or `IProblemDetailsService`.
   - **nothing can leave out what follows:** no `#if`, `#elif`, `#else` or `#endif` and no `goto` before the deciding call, no `return` in a branch, and no `return` where the builder is created. A `return` statement of a helper ends it: what follows it does not run, and the walk goes on after the call.
   - **an extension method of the source is followed one level deep:** `builder.Services.AddApi()`, also at the end of a chain (`builder.Services.AddCors().AddApi()`) or as a static call (`ApiSetup.AddApi(builder.Services)`), where `AddApi(this IServiceCollection services, …)` is declared in the backend's project with a body and never assigns `services` again. Its statements are read as if they stood at the call, by the same rules, on `services`: a call of `AddProblemDetails()` or of MVC on it decides; a call of another helper of the source in it is not followed (a second level), nor is anything in a lambda. Its arguments must be understood (`builder.Configuration`) and must not hand on the builder. **A helper that is handed a delegate is not followed** (`builder.Services.AddApi(s => s.AddControllers())`, a method group, an argument for a parameter of a delegate type; an optional one that is not passed is fine): it can run it before `AddProblemDetails()`, also through a method of the framework (`new List<IServiceCollection> { services }.ForEach(parts)`). A helper in a chain runs before the call after it, and is read first: in `builder.Services.AddApi().AddControllers()`, an `AddProblemDetails()` in `AddApi()` decides. A method of a referenced project or a package has no source here and is not understood; a static method that is no extension method (`Startup.ConfigureServices(builder.Services)`) is not followed. A helper called twice is read at each call; once one decides, the rest does not matter.

   <!-- illustration: AddProblemDetails() first, through an extension method of the backend -->
   ```csharp
   var builder = WebApplication.CreateBuilder(args);
   builder.Services.AddCors();
   builder.Services.AddApi();             // read: AddProblemDetails() first
   builder.Services.AddKioskStore("…");   // after the deciding call: anything
   builder.Services.AddControllers();     // registers MVC second

   public static class ApiSetup
   {
       public static IServiceCollection AddApi(this IServiceCollection services)
       {
           services.AddHttpContextAccessor();
           services.AddProblemDetails();
           return services;
       }
   }
   ```
3. **All calls in one method** (#368): otherwise, where every call of `AddProblemDetails()` and of `AddControllers()` or a sibling in the source is a statement of one method body, or of the top-level statements, itself or in a chain of calls (not in a branch, a loop, a lambda, a local function, a conditional access `?.`, or another method), all on one service collection, with no `#if`, `#elif`, `#else` or `#endif` among them: MVC first there is "MVC first". "`AddProblemDetails()` first" needs in addition the builder as in rule 2, created in the same body, and everything from it to `AddProblemDetails()` understood. A collection that comes in as a parameter (`Startup.ConfigureServices(IServiceCollection services)`) can have MVC registered before the method is called, so it is not read that way.

Where `AddControllers()` comes first, the client has the members and `errors` optional, `SW2037` and `SW2029` name the operations and say so; where `AddProblemDetails()` is read to come first, the members and `errors` are as declared and nothing warns, except for a polymorphic problem, which lacks its discriminator in either order. Where the order is not read, the warnings stay as for "after", and name what kept it from being read (the call, "the service collection comes from outside this method (a parameter)", "a preprocessor directive", "AddApi() assigns its parameter services again", "a helper is followed one level deep only", "a helper called with a delegate is not followed"). **The message names every obstacle** up to the deciding call (#396), in the order of the source, one for each statement, the first as the reason and the others after `also:`, five at most and then how many more (`builder.Services.AddDbContext<KioskDb>() before AddProblemDetails() is code of the backend's own or of a package, not of the shared framework; also: Console.WriteLine("starting") before AddProblemDetails() is no call on the builder or its services`). Where nothing after an obstacle can be read, it says so (`… is handed on, where code can register anything on it; nothing after it is read`, for the builder or its services put into a variable, a `return` where the builder is created, or the host built, `builder.Build()`, before the deciding call); after an obstacle, the list ends at `builder.Build()`, after which nothing is registered. **Two ways out:** set [the key](#saying-the-order-in-signweaveyaml), or, where what kept the order from being read comes after the builder is created (a package method, a call of the backend's own, a statement of another kind), call `AddProblemDetails()` directly after `WebApplication.CreateBuilder(…)`, before it; the message says so where that helps for every obstacle it names ("before all of them" where it names more than one). It does not help for what comes before the builder, a hosting startup, a writer of the backend's own, or a second host.

**Not seen at all**, so a wrong "`AddProblemDetails()` first" is possible there; set `responses.problemDetailsOrder: afterControllers` if one of them registers MVC or a writer first:

- **a hosting startup that is not declared in the source:** one of a referenced assembly named in `appsettings.json` (`"hostingStartupAssemblies": "Library"`, measured: `CreateBuilder()` runs it, and one that calls `AddControllers()` puts MVC's writer first), and, not measured but read from the same setting of the host, one named in the environment outside the source (`ASPNETCORE_HOSTINGSTARTUPASSEMBLIES`; set in the source before the builder is created, it keeps the order unread), on the command line (`--hostingStartupAssemblies`) or in `WebApplicationOptions`. SignWeave reads no file of the project but its source.
- **a package or a referenced project called after `AddProblemDetails()` that inserts a writer at the front of the collection** (measured: its writer writes every problem).
- **a request whose `Accept` the service's writer does not take:** under "`AddProblemDetails()` first", the service's writer writes a problem where the request has no `Accept`, or one that takes JSON (`*/*`, `application/json`, `application/problem+json`, a browser's `text/html,…,*/*;q=0.8`); with only `text/html`, `text/plain` or `application/xml`, MVC's writer writes it, without the members of a subclass (measured with ASP.NET Core 10). The generated clients send no `Accept` (.NET) or `*/*` (`fetch`), which the service's writer takes; a caller that sets another one on the `HttpClient` or in the `headers` of a request loses the members.

#### Saying the order in `signweave.yaml`

Where `AddProblemDetails()` does come first and the source does not show it (`Startup.ConfigureServices`, a package method before it, a helper two levels deep), say it; and where `AddProblemDetails()` is called in a package or a referenced project, which the source does not show either (without the key such a backend is read as one without `AddProblemDetails()`, and the client requires members MVC's writer leaves out where it comes first):

```yaml
responses:
  problemDetailsOrder: beforeControllers   # or afterControllers
```

- **What the key asserts:** `beforeControllers`, that the backend registers `AddProblemDetails()` before `AddControllers()` and its siblings, with no writer of its own or of a package before it, so the service's own writer writes the problems of controller actions; `afterControllers`, that MVC is registered first. SignWeave believes it and does not read the order: `beforeControllers` reads as "`AddProblemDetails()` first", `afterControllers` as "MVC first", and the messages say that the key says so, without a reason why the order is not read.
- **What a wrong value costs:** a wrong `beforeControllers` makes the client require the members of a subclass and `errors` that the server leaves out: `undefined` in TypeScript where the type says a value, `null` in a .NET member that is not nullable. A wrong `afterControllers` only keeps them optional, with `SW2037` and `SW2029`: checks that are not needed.
- **Where the source shows the other order** with certainty (rules 2 and 3 decide), the key wins, as the project's own assertion, and warning `SW5008` says what the source shows. Where the source shows no `AddProblemDetails()`, the key is believed all the same: it says what a package or a referenced project does.

### Empty errors filled by status code pages

With `AddProblemDetails()` and `UseStatusCodePages()` the server writes a `ProblemDetails` into an error response that has no body: an action's `NotFound()`, and the 401 and 403 of the authorization middleware. SignWeave detects the two calls (ADR 0032), and every error arm without a body then has an optional `ProblemDetails` body: `{ status: 404 }` becomes `{ status: 404; body?: ProblemDetails }`, and `NotFound` becomes `NotFound(ProblemDetails? Value)`.

- **Optional,** because the middleware does not fill every answer. Registered behind `UseAuthorization()`, it never sees that middleware's 401. And where `AddControllers()` comes before `AddProblemDetails()`, an empty answer of a controller without `[ApiController]` stays empty, its 401 and 403 included: MVC's problem writer comes first and writes nothing for such a controller ([the order of the calls](#the-order-of-addproblemdetails-and-addcontrollers)).
- **An arm with a body stays as it is,** and so does an arm from a global declaration (below). An empty arm of the action for a status a global declaration names gets the `ProblemDetails` and the global body (below).
- **An action that answers a status both empty and with a body** gets the `ProblemDetails` next to that body (#334): the pages fill the empty answer, and the body arrives as it is. The body may be typed by an annotation on the action or on its controller, an [API convention](#api-conventions), a [result type of your own](#a-result-type-of-your-own), a [global declaration](#one-error-body-for-the-whole-api) or another member of `Results<…>` (`Results<Ok<Lantern>, NotFound, NotFound<DenialProblem>>`). **The same holds for the empty 401 or 403 of the authorization middleware** (#344) under [`[Authorize]`](#401-and-403-from-authorize) or [authorization without an attribute](#authorization-without-an-attribute), next to a body of the action for that status, typed the same ways: the pages fill the middleware's answer, the action's own arrives as it is:

  <!-- illustration: an action that answers 401 in two ways -->
  ```csharp
  [HttpPost("{id:int}/unlock")]
  [ProducesResponseType<DenialProblem>(401)]
  public Results<Ok<Lantern>, UnauthorizedHttpResult, JsonHttpResult<DenialProblem>> Unlock(int id) => …;

  // The middleware's 401 instead of the action's own empty one: the same arm.
  [Authorize]
  [HttpGet("vault")]
  [ProducesResponseType<DenialProblem>(401)]
  public Results<Ok<Lantern>, JsonHttpResult<DenialProblem>> Vault() => …;
  ```

  | The typed body | With status code pages and `AddProblemDetails()` | TypeScript | .NET |
  |---|---|---|---|
  | `DenialProblem`, no `ProblemDetails`, written as `application/json` | both, told apart by the content type | `kind: "ProblemDetails"` or `"DenialProblem"` | `Unauthorized(ProblemDetails? ProblemDetails, DenialProblem? DenialProblem)` |
  | the same, which the source says is written as `application/problem+json` (see [evidence 4](#an-arm-with-several-bodies)) | both, which the content type does not tell apart: warning `SW2004` | `body?: ProblemDetails \| DenialProblem` | `Unauthorized(JsonElement? Value)` |
  | `RefusalProblem : ProblemDetails` | both, which nothing tells apart: warning `SW2004` | `body?: ProblemDetails \| RefusalProblem` | `Unauthorized(JsonElement? Value)` |
  | `ValidationProblem` next to an empty `BadRequest`, unless `AddProblemDetails()` is read to come before `AddControllers()` | both without `errors`, which are optional there ([above](#validation-problems-under-addproblemdetails)) | `body?: HttpValidationProblemDetails` | `BadRequest(HttpValidationProblemDetails? Value)` |
  | `ValidationProblem` next to an empty `BadRequest`, where `AddProblemDetails()` is read to come before `AddControllers()` ([the order of the calls](#the-order-of-addproblemdetails-and-addcontrollers)), or where only the key `responses.emptyErrorBody: problemDetails` declares the pages, without `AddProblemDetails()` | both problem JSON, the validation problem with its `errors`, which nothing tells apart: warning `SW2038` ([A plain problem or a validation problem](#a-plain-problem-or-a-validation-problem)) | `body?: ProblemDetails \| HttpValidationProblemDetails` | `BadRequest(ProblemDetails? Value)` |
  | `object` | nothing to add: the body is read as it arrives | `body?: unknown` | `NotFound(object? Value)` |
  | any, without the two calls | the typed body, optional: the empty answer has no body or plain text | `body?: DenialProblem` | `Unauthorized(DenialProblem? Value)` |

  Without both bodies, the filled answer arrived under the typed one: in TypeScript a `DenialProblem` whose `flavor` was missing, in .NET a `DenialProblem` with `Flavor` null. The same arm as for a [global body](#one-error-body-for-the-whole-api) of the status. The 400 of [model validation](#400-from-model-validation) is no body of the action: an empty `BadRequest` next to it alone keeps the arm `ValidationProblemDetails`, optional, whose `errors` is then optional ([400 from model validation](#400-from-model-validation)).

  For the middleware's 401 or 403:
  - **Only where the action declares a body for that status.** An operation under `[Authorize]` without one keeps the derived arm, `ProblemDetails` optional, as above; an `[AllowAnonymous]` operation has no derived arm, and its annotated body stays as it is.
  - **A 401 or 403 that `responses.global` or a global filter declares stays as declared,** with a body or without one (`typeof(void)`), with the pages or without: the declaration is taken at its word, that the middleware's answer has that body ([One error body for the whole API](#one-error-body-for-the-whole-api)). Where the authentication handler writes nothing (JWT bearer without an event that writes the body) and the pages fill its answer, that `ProblemDetails` arrives under the declared type, mistyped as before, and nothing warns.
  - **Whether the pages run before the authorization middleware** is not read, as for every arm here: registered behind `UseAuthorization()`, they leave its answer empty, and the `ProblemDetails` form never arrives. A cookie scheme's 401 or 403 with a `Location` ([Navigation results](#navigation-results)) is filled the same way.
- **Status code pages with a handler or a format of their own,** `UseStatusCodePagesWithReExecute` and `UseStatusCodePagesWithRedirects` change nothing. Next to `AddProblemDetails()` they are warning `SW2009`: say what they write with `responses.emptyErrorBody: problemDetails` or `none` in `signweave.yaml`. The key replaces the detection.

### A status the operation does not declare

Every other status arrives in the catch-all arm, with the response's text in `body`. When the response's content type is JSON and the text parses, the arm also has the parsed value in `json` (ADR 0020), so an error object written by a middleware does not have to be parsed again:

<!-- snippet: tests/SignWeave.Docs.Tests/Examples/typescript/responses.ts#catch-all -->
```ts
export function describeUnexpected(result: { status: number; body: string; json?: unknown }): string {
    // `body` is always the response's text. `json` is there as well when the response said it
    // is JSON and the text parsed.
    const error = result.json as { message?: string } | undefined;
    return error?.message ?? `HTTP ${result.status}: ${result.body}`;
}
```

<!-- snippet: tests/SignWeave.Docs.Tests/Examples/dotnet/Responses.cs#catch-all -->
```csharp
public static string Describe(NotesGetResult.Unexpected unexpected)
    // Body is always the response's text. Json is there as well when the response said it
    // is JSON and the text parsed.
    => unexpected.Json is { ValueKind: JsonValueKind.Object } json && json.TryGetProperty("message", out var message)
        ? message.GetString() ?? ""
        : $"HTTP {unexpected.Status}: {unexpected.Body}";
```

The value is not typed (`unknown`, `JsonElement?`). A response without a content type is not tried.

## An arm with several bodies

A status can carry more than one body: two results of the action (`Results<Ok<Shelf>, Ok<Crate>>`), the action's own error next to the [global one](#one-error-body-for-the-whole-api), the framework's `ProblemDetails` or `ValidationProblemDetails` next to either. The generator decides for each such arm whether a client can tell at run time which form arrived ([ADR 0038](../adr/0038-response-body-forms.md)), by this evidence, strongest first:

1. **The JSON kind:** a string, a number, a boolean, an object, an array. A string form also takes a body that is no JSON.
2. **An enum member every form always writes, with values of its own** in each (not a `[Flags]` enum). Each form is then tested by its values, and a value in no form's set, such as an enum's `default` written as `0`, is none of them.
3. **A member one form always writes** (required, never null unless its code has no nullable annotations, no ignore condition such as `WhenWritingDefault`) **and the other forms do not have.** The others have to be closed: **no other type can stand for them**, without extension data (`[JsonExtensionData]`, as `ProblemDetails` has, also a base's), and no dictionary. The server writes the run-time type of a response body, so an instance of a derived class may have any member. A type is closed when it is sealed or a struct, or when **no type of the source the generator reads derives from it** (your project and the referenced projects whose source is at hand): an ordinary record or class qualifies without `sealed`. Open are a type with a derived type in that source, an abstract type, an interface, and a type of a package or a compiled assembly that is not sealed; where a derived type is why two forms cannot be told apart, `SW2004` names it.

   **A limit:** a type deriving from one of yours in an assembly whose source is not read (a plug-in built on your contracts) is not seen. Its instance arrives under the kind of the first form whose test it passes, which may be another form's when it carries that form's member. Seal the type to rule that out.
4. **The content type `application/problem+json`,** for a `ProblemDetails` or `ValidationProblemDetails` the framework writes (model validation, the client error mapping of `[ApiController]`, status code pages, the exception handler, `Problem()`, `ValidationProblem()`), where no other form is a `ProblemDetails`. A `ProblemDetails` an action returns in a typed result is written as `application/json`. This assumes that only the framework's problem details carry that content type: a middleware that writes a type of your own with it (`WriteAsJsonAsync(error, null, "application/problem+json")`) is not read, and its body arrives as the `ProblemDetails` form. Where the source says that a body of your own is written with that content type, next to the `ProblemDetails` of status code pages the content type tells nothing apart (#334), and the arm is a union with `SW2004`. Read are:
   - any content type of an annotation on the action or its controller, of an API convention, of a result type's metadata and of a global filter, the additional ones included (`[ProducesResponseType<DenialProblem>(401, "application/problem+json")]`, `[ProducesResponseType(typeof(DenialProblem), 404, "application/json", "application/problem+json")]`);
   - a `[Produces]` on the action or its controller that names it, for every error status of the action;
   - a return statement of the action that writes it with a constant: `TypedResults.Json(denial, contentType: "application/problem+json", statusCode: 401)` and `Results.Json(…)`, for that status, or for every error status where the status is no constant; `new ObjectResult(denial) { StatusCode = 401, ContentTypes = { "application/problem+json" } }`. Return statements are read as for `SW2024`: not those of a helper method, a local function or a lambda.

   **Not read,** and so still taken as the `ProblemDetails` form: a body of your own written with that content type where the source does not show it, by a helper method, a filter, a middleware, a content type that is no constant, or `ContentTypes` assigned a collection (`ContentTypes = new MediaTypeCollection { … }`) instead of initialised. TypeScript hands it out with `kind: "ProblemDetails"`, .NET as a `ProblemDetails` whose members are in `Extensions`; nothing warns. Declare the content type on the annotation (`[ProducesResponseType<DenialProblem>(401, "application/problem+json")]`) to have the union instead.

Member names are compared whatever their case.

**Where a client can tell them apart,** the arm is split. In TypeScript each form has its `kind`, the body's type as the client writes it, and the empty response has none:

<!-- illustration: an excerpt of generated types -->
```ts
get(id: number): Promise<
    | ApiResponse<200, Order>
    | ApiResponseWithKind<404, "ProblemDetails", ProblemDetails>
    | ApiResponseWithKind<404, "ErrorInfo", ErrorInfo>
    | ApiResponseWithoutKind<404>
    | UnexpectedResponse>;
```

The types are listed in [The arms have names](#the-arms-have-names). With `expectStatus(call, 404)` the result keeps all three 404 arms, and `kind` still tells them apart.

In .NET the case of the status has one member per form, named after its type, and the one that arrived is set. A type named like a member that [every result has](#what-every-result-has), such as `Status`, gives a member with a number (`Status2`).

<!-- illustration: an excerpt of generated types -->
```csharp
public sealed record NotFound(ProblemDetails? ProblemDetails = null, ErrorInfo? ErrorInfo = null) : OrdersGetResult;

// case OrdersGetResult.NotFound { ErrorInfo: { } error }: …
```

- **The forms are tested in an order,** and each has a test of its own where it can: a member it always writes, an enum member's values, the problem content type, or its JSON kind if it is no object. **A body that passes none of the tests arrives in the catch-all arm** (`unexpected: true`, `Unexpected` in .NET), with its text and its JSON, although its status is declared: an answer of a proxy is not forced into a form.
- **The default form:** an object form without a member it always writes has no test of its own, and is told apart only by not being the others. It is tested last and takes every body the other tests do not take; then nothing of that status reaches the catch-all arm.
- **Reading is lenient for an error arm** (ADR 0027): an empty body, a text that is no JSON without a string form, and the JSON `null` are the arm without a body (in .NET also JSON that does not deserialize).
- **A typed body next to one nobody declares** (`Results<Ok<Shelf>, Ok<IShape>>`, where an interface or a type of a package is read as `object`) is read by its content type, as [a body nobody declares](#a-body-nobody-declares): `body?: unknown` in TypeScript, `object? Value` in .NET, and `SW2004` says that the typed form is not told apart.
- **Where a client cannot tell them apart,** the arm stays an untagged union, `body?: ErrorInfo | OtherError` in TypeScript and `JsonElement? Value` in .NET, and warning `SW2004` names the forms. Read such a `JsonElement` with the options the generated client deserializes with: the .NET façade builds them from the backend's options, with its naming policy, a `JsonStringEnumConverter` where the backend writes enums as names, and a `NumberHandling` where it writes numbers as strings or `NaN` and the infinities by name, then applies `ConfigureJson`. Default `JsonSerializerOptions` leave members of another casing `null` without an error:

  <!-- illustration: an excerpt of the generated façade -->
  ```csharp
  var o = new global::System.Text.Json.JsonSerializerOptions
  {
      PropertyNamingPolicy = global::System.Text.Json.JsonNamingPolicy.CamelCase,
  };
  o.Converters.Add(new global::System.Text.Json.Serialization.JsonStringEnumConverter(global::System.Text.Json.JsonNamingPolicy.CamelCase));
  _options.ConfigureJson?.Invoke(o);
  ```

  Build the same options where you deserialize such a value (`value.Deserialize<ErrorInfo>(options)`).
- **A success body that may be `null`** is split as well. The JSON `null`, an empty body and the 204 MVC answers for a null value are none of the forms: they arrive as the arm without a kind, `ApiResponseNullWithoutKind<200>` in TypeScript, the case with every member null in .NET. `ok()` gives the union of the forms' bodies and `null`, without the kind.
- **A .NET result with several forms in its success arm that the client tells apart has no `EnsureSuccess()`:** there is no one type it could return. Match on the arm and its members ([Taking a result apart](#taking-a-result-apart-net)).
- **Not split, with `SW2004` and its reason:** an arm with a file among its bodies, which is read as a file.
- **The framework's plain `ProblemDetails` next to a validation problem** is no union with `SW2004`: see [below](#a-plain-problem-or-a-validation-problem).

## A plain problem or a validation problem

An arm can have two of the framework's problems for one status: the plain `ProblemDetails` and a validation problem, `ValidationProblemDetails` or `HttpValidationProblemDetails` (#358). They meet where:

- **model validation's 400** ([above](#400-from-model-validation)) stands next to a `ProblemDetails` that is declared for 400: by `responses.global` or a global filter (`ProducesResponseTypeAttribute<ProblemDetails>(400)`, [One error body for the whole API](#one-error-body-for-the-whole-api)), an annotation on the action or its controller, an API convention, or a result type that names it (`BadRequest<ProblemDetails>`, [a result type of your own](#a-result-type-of-your-own));
- **an annotation of a validation problem** stands next to a global `ProblemDetails` of its status, or the action's results have both (`Results<Ok<Lantern>, BadRequest<ProblemDetails>, ValidationProblem>`);
- **status code pages fill an empty answer** next to an annotation of a validation problem, or next to the typed `ValidationProblem` where `responses.emptyErrorBody: problemDetails` declares the pages without `AddProblemDetails()`, or where `AddProblemDetails()` is read to come before `AddControllers()` ([Empty errors filled by status code pages](#empty-errors-filled-by-status-code-pages)).

The client does not tell the two apart by itself: `ProblemDetails` keeps any member as extension data, so a validation problem is also a `ProblemDetails`, and `errors` is no evidence. It does not use the content type either: the framework writes both as `application/problem+json` in most cases, but a `ProblemDetails` that an action returns as the value of a typed result (`BadRequest<ProblemDetails>`) arrives as `application/json`, and under `[Produces("application/json")]` so do the problem of `BadRequest(problem)` and the one of model validation. The client hands out both in one arm, untold:

<!-- illustration: an excerpt of generated types -->
```ts
create(body: SignalDraft): Promise<ApiResponse<201, Signal> | ApiResponseOptionalBody<400, ProblemDetails | ValidationProblemDetails> | UnexpectedResponse>;
```

In .NET the case is `BadRequest(ProblemDetails? Value)`: `ProblemDetails`, the base of both, which reads either. The `errors` of a validation problem are an entry of `Value.Extensions`, a `JsonElement`, where they arrived; a plain problem has no such entry, and `Extensions` is null where it has no extension member at all:

<!-- snippet: tests/SignWeave.Docs.Tests/Examples/dotnet/Problems.cs#untold-errors -->
```csharp
// Without the key the arm is BadRequest(ProblemDetails? Value): the errors of a validation
// problem are an extension member. A plain problem has none, and may have no Extensions at all.
public static IReadOnlyDictionary<string, string[]>? ErrorsOf(ProblemDetails? problem)
    => problem?.Extensions?.TryGetValue("errors", out var errors) == true
        && errors.ValueKind == System.Text.Json.JsonValueKind.Object
            ? System.Text.Json.JsonSerializer.Deserialize<Dictionary<string, string[]>>(errors)
            : null;
```

Warning `SW2038` says it, with the number of such operations and the first five: one line per target, not per operation, and one entry `SW2038 responses.problemDiscriminator` in a baseline accepts it for every target. `SW2004` is not reported for the pair alone.

- **Not where the status is declared without a type** (`[ProducesResponseType(400)]`, a global filter without a type, MVC's `BadRequest()` behind `BadRequestResult`): the framework's `ProblemDetails` then stands for both, as before, without a warning. Under `DefaultApiConventions` the 400 of an action that model validation applies to is the `ValidationProblemDetails` alone ([API conventions](#api-conventions)), also without a warning.
- **The rules for `errors` come first.** Where an empty answer next to model validation's 400 makes the arm `ValidationProblemDetails` alone ([An empty 400 next to it](#an-empty-400-next-to-it), #345), or `AddProblemDetails()` makes the typed `ValidationProblem` arrive without `errors` ([above](#validation-problems-under-addproblemdetails), #343), the arm has one body, and no pair. `SW2037` (#352) leaves model validation's 400 out, and an empty answer of MVC's (#351) is not flagged where the arm has a plain `ProblemDetails`, as before.
- **A body of your own in the same arm** (`[ProducesResponseType<Denial>(400)]` next to a global `ProblemDetails` and model validation) makes it an arm with several bodies as before: the forms are told apart by the evidence where they can be, with `SW2004` where not, and `responses.problemDiscriminator` does not apply to it.

### Telling them apart

The backend can write a member into the framework's problems that says which one a problem is, and `signweave.yaml` declare it. Measured with ASP.NET Core 10 (`ProblemPairRoundTripTests`), a contract modifier does it for model validation's 400, a result of `HttpResults` (`TypedResults.BadRequest(problem)`, `TypedResults.Problem(…)`) and a middleware's problem (`IProblemDetailsService`, `WriteAsJsonAsync`), without `AddProblemDetails()` and with it registered before `AddControllers()` and status code pages:

In a project of the Web SDK, whose implicit usings have `Microsoft.AspNetCore.Http` and `Microsoft.Extensions.DependencyInjection`, the class needs these `using` lines:

<!-- snippet: tests/SignWeave.Docs.Tests/Backend/Lighthouse.cs#problem-kinds-usings -->
```csharp
using System.Text.Json.Serialization.Metadata;
using Microsoft.AspNetCore.Mvc;
```

<!-- snippet: tests/SignWeave.Docs.Tests/Backend/Lighthouse.cs#problem-kinds -->
```csharp
public static class ProblemKinds
{
    public static void AddProblemKinds(IServiceCollection services)
    {
        // Both options: MVC writes model validation's problem with the first, a result of
        // HttpResults and the problem writer of AddProblemDetails() with the second.
        // PostConfigure runs after every Configure, so the modifier wraps the resolvers that
        // AddProblemDetails() adds as well.
        services.PostConfigure<Microsoft.AspNetCore.Mvc.JsonOptions>(options =>
            options.JsonSerializerOptions.TypeInfoResolver = options.JsonSerializerOptions.TypeInfoResolver!.WithAddedModifier(Write));
        services.PostConfigure<Microsoft.AspNetCore.Http.Json.JsonOptions>(options =>
            options.SerializerOptions.TypeInfoResolver = options.SerializerOptions.TypeInfoResolver!.WithAddedModifier(Write));
    }

    // "$type": "validation" for a validation problem, "problem" for the framework's other problems.
    private static void Write(JsonTypeInfo type)
    {
        if (type.Type != typeof(ProblemDetails) && type.Type != typeof(HttpValidationProblemDetails) && type.Type != typeof(ValidationProblemDetails))
            return;
        var kind = type.CreateJsonPropertyInfo(typeof(string), "$type");
        kind.Get = problem => problem is HttpValidationProblemDetails ? "validation" : "problem";
        kind.Order = -100;   // first, as a discriminator is written
        type.Properties.Add(kind);
    }
}
```

```yaml
responses:
  problemDiscriminator:
    property: $type            # the member's wire name, compared whatever its case
    problem: problem           # its value in a plain ProblemDetails
    validation: [validation]   # its values in a validation problem
```

- **Both options:** MVC writes model validation's 400 with `Microsoft.AspNetCore.Mvc.JsonOptions`, a result of `HttpResults`, `WriteAsJsonAsync` and the problem writer of `AddProblemDetails()` with `Microsoft.AspNetCore.Http.Json.JsonOptions`. A modifier on one of them leaves the member out of the other's problems.
- **`PostConfigure`:** `AddProblemDetails()` adds a resolver of its own for the problem types. A modifier added in `Configure` (or `AddJsonOptions`) before that call is not reached for those types; `PostConfigure` wraps the whole chain, whatever the order of the calls.
- **Where `AddProblemDetails()` comes after `AddControllers()`,** a validation problem a controller action hands to the problem writer arrives as a plain problem without `errors` ([above](#validation-problems-under-addproblemdetails)), and so with `"$type": "problem"`: the member says what arrives.
- **Not with polymorphism attributes:** `[JsonPolymorphic]` and `[JsonDerivedType]` cannot be put on the framework's types, and polymorphism options set for `ProblemDetails` in a resolver are not applied to model validation's 400, and made a problem of a subclass of your own answer 500. A member the contract adds is written by every serializer that uses the options.
- **Warning `SW1004`:** SignWeave does not read contract modifiers, so it warns once for each of the two options (subject `serialization.rest`) that what the modifier changes is not in the client. It changes no member the client has. Both have the same subject, so one baseline entry, `SW1004 serialization.rest`, accepts them ([baseline](cli-and-msbuild.md)); it also accepts any other `SW1004` of the REST options.

With the key, the arm is split by the member's values, as any arm with several bodies ([above](#an-arm-with-several-bodies)), and `SW2038` ends:

<!-- snippet: tests/SignWeave.Docs.Tests/Backend/Lighthouse.cs#lanterns-controller -->
```csharp
[ApiController, Route("lanterns")]
public sealed class LanternsController : ControllerBase
{
    // 400: model validation's problem for a draft without a name, or the action's own.
    [HttpPut("{id:int}")]
    public Results<Ok<Lantern>, BadRequest<ProblemDetails>> Rename(int id, LanternDraft draft)
        => id == 0
            ? TypedResults.BadRequest(new ProblemDetails { Title = "Lantern 0 cannot be renamed." })
            : TypedResults.Ok(new Lantern(id, draft.Name));
}
```

<!-- snippet: tests/SignWeave.Docs.Tests/Examples/typescript/problems.ts#problem-kinds -->
```ts
export async function renameLantern(baseUrl: string, id: number, name: string): Promise<string> {
    const lanterns = createLanternsClient(createHttpAdapter({ baseUrl }));
    const result = await lanterns.rename(id, { name });

    // Also a problem without "$type", or with a value the key does not list.
    if (result.unexpected) return `HTTP ${result.status}`;
    if (result.status === 200) return result.body.name;               // Lantern
    if (result.kind === "ValidationProblemDetails") {
        // "$type": "validation": the messages per field.
        return Object.values(result.body.errors).flat().join(" ");
    }
    if (result.kind === "ProblemDetails") return result.body.title ?? "Refused";   // "$type": "problem"
    return "Refused";                                                    // a 400 without a body
}
```

<!-- snippet: tests/SignWeave.Docs.Tests/Examples/dotnet/Problems.cs#problem-kinds -->
```csharp
public static async Task<string> RenameLanternAsync(ILighthouseClient client, int id, string name)
    => await client.Rest.Lanterns.RenameAsync(id, new LanternDraft(name)) switch
    {
        LanternsRenameResult.Ok ok => ok.Value.Name,                                   // Lantern
        // "$type": "validation": the messages per field.
        LanternsRenameResult.BadRequest { ValidationProblemDetails: { } validation }
            => string.Join(" ", validation.Errors.Values.SelectMany(messages => messages)),
        // "$type": "problem".
        LanternsRenameResult.BadRequest { ProblemDetails: { } problem } => problem.Title ?? "Refused",
        LanternsRenameResult.BadRequest => "Refused",                                  // a 400 without a body
        // Also a problem without "$type", or with a value the key does not list.
        LanternsRenameResult.Unexpected unexpected => $"HTTP {unexpected.Status}",
        _ => throw new InvalidOperationException(),
    };
```

- **Each form has its test:** the validation problem takes a body whose member has one of the `validation` values, the plain problem one with the `problem` value. The values are compared exactly, the member's name whatever its case.
- **A problem without the member,** or with a value the key does not list (a problem some other code writes, a proxy's answer), passes neither test and arrives in the catch-all arm, with its text and its JSON (`unexpected: true`, `Unexpected` in .NET). An empty answer is the arm without a body, as before.
- **The key has to match the deployed backend.** Where the backend does not write the member, an older deployment or one with the modifier on only one of the two JSON options, every such 400 (or those of the other options) arrives in the catch-all arm: a `switch` on `BadRequest` no longer matches them, and nothing warns. Deploy the backend before the client that has the key.
- **The values are JSON strings:** the backend writes them as strings, and a value that YAML reads as a number (`problem: 1`) is compared as the string `"1"`, which a JSON number never matches. Quote such a value in YAML and write it as a string.
- **`errors` keeps what the other rules give it:** required, or optional where [`SW2029`](#validation-problems-under-addproblemdetails) or [an empty 400](#an-empty-400-next-to-it) make it so.
- **Every arm with the pair** is split by the key, nothing else: an arm without the pair, and a backend without it, generate the same with the key as without it.
- **The key is checked:** it is a mapping, `property` and `problem` are single values and may not be empty, `validation` is a list with at least one value, and no value may be empty, listed twice, or both the `problem` value and a `validation` one; the run stops with the key named ([Configuration](configuration.md)).

## One error body for the whole API

When a middleware writes your errors (an exception handler that answers 400, 404 or 500 with one error type, an authorization result handler that writes 403), no action shows it. Declare it once, the way ASP.NET Core itself is told: as a response type among MVC's global filters (ADR 0032). ApiExplorer, and with it your OpenAPI document, reads the same declaration.

<!-- snippet: tests/SignWeave.Docs.Tests/Backend/Reporting.cs#global-arm -->
```csharp
public sealed record ErrorInfo(string Code, string Message);

public static class Startup
{
    public static IMvcBuilder AddBackend(IServiceCollection services)
        => services.AddControllers(options =>
        {
            // Every operation can answer 500 with an ErrorInfo: the middleware below writes it.
            options.Filters.Add(new ProducesResponseTypeAttribute<ErrorInfo>(500));
        });

    public static void UseErrors(WebApplication app)
        => app.Use(async (context, next) =>
        {
            try
            {
                await next(context);
            }
            catch (InvalidOperationException e)
            {
                context.Response.StatusCode = 500;
                await context.Response.WriteAsJsonAsync(new ErrorInfo("failed", e.Message));
            }
        });
}
```

- **Every operation gets these arms** (global arms), typed with the declared body; an entry of `responses.global` can limit its arm to the operations that answer its status already ([below](#only-where-the-status-is-answered-scope)). The example declares one status; for a 400 the arm is `{ status: 400; body?: ErrorInfo }` and `BadRequest(ErrorInfo? Value)`. Both forms of the attribute are read: `new ProducesResponseTypeAttribute(typeof(ErrorInfo), 400)` and `new ProducesResponseTypeAttribute<ErrorInfo>(400)`.
- **401 and 403 are different:** they never add an arm. They give their body to the arm that `[Authorize]` derives (see above), so an anonymous operation has no 401 or 403 arm, and an operation under a plain `[Authorize]` has a typed 401 and no 403.
- **Error statuses only:** a global arm is declared for 400 to 599. A response type added globally for another status is not applied (warning `SW2009`).
- **An arm the action declares itself joins the global arm of its status:** for a status in its return type (`BadRequest<OwnError>`) or in an annotation on the action or its controller, the action writes its body and the middleware writes the global one, for the same operation. The arm has both:

  | The action's own arm | With a global `ErrorInfo` for the status | TypeScript | .NET |
  |---|---|---|---|
  | `NotFound<ErrorInfo>`: the same type | one body | `body?: ErrorInfo` | `NotFound(ErrorInfo? Value)` |
  | `TypedResults.NotFound()`: no body | the global body, optional | `body?: ErrorInfo` | `NotFound(ErrorInfo? Value)` |
  | the same with status code pages (`AddProblemDetails()` and `UseStatusCodePages()`) | their `ProblemDetails` and the global body, told apart by the content type | `kind: "ProblemDetails"` or `"ErrorInfo"` | `NotFound(ProblemDetails? ProblemDetails, ErrorInfo? ErrorInfo)` |
  | MVC's `NotFound()` (`NotFoundResult`), `[ProducesResponseType(404)]` without a type, under `[ApiController]` | the `ProblemDetails` MVC writes into it (ADR 0019) and the global body, told apart by the content type | `kind: "ProblemDetails"` or `"ErrorInfo"` | `NotFound(ProblemDetails? ProblemDetails, ErrorInfo? ErrorInfo)` |
  | `BadRequest<OwnError>`: another type that a member tells apart | both, told apart | `kind: "OwnError"` or `"ErrorInfo"` | `BadRequest(OwnError? OwnError, ErrorInfo? ErrorInfo)` |
  | `BadRequest<string>`, `[ProducesResponseType<string>(400)]`: a text | both, told apart by the JSON kind | `kind: "string"` or `"ErrorInfo"` | `BadRequest(string? String, ErrorInfo? ErrorInfo)` |
  | `TypedResults.BadRequest<ProblemDetails>`: a problem of the action's own | both, which nothing tells apart: warning `SW2004` | `body?: ProblemDetails \| ErrorInfo` | `BadRequest(JsonElement? Value)` |

  - **Which form arrived** is said where a client can tell: see [An arm with several bodies](#an-arm-with-several-bodies). A `ProblemDetails` the action returns in a typed result is written as `application/json`, like the global body, and an open type with extension data may have any member, so nothing tells those two apart.
  - **A text among the bodies** is read by the response's content type: JSON is parsed, so a JSON string is the string without its quotes, and any other content type is the text as it is. `BadRequest("…")` behind `ActionResult<T>` is `text/plain` unless the request accepts JSON only ([above](#a-string-response)).
  - An action under `[Authorize]` that answers 401 or 403 itself without a body (`UnauthorizedHttpResult`, `ForbidHttpResult`) shares the arm of the middleware's 401 or 403, which has the global body. An anonymous operation's own 401 or 403 stays as declared: the middleware never answers it with one.
- **A global 400 next to the 400 of model validation is one arm with either body:** an operation whose request `[ApiController]` validates ([above](#400-from-model-validation)) answers 400 with the global type or with a `ValidationProblemDetails`. A client tells them apart where it can ([below](#an-arm-with-several-bodies)): by the `errors` the validation problem always has, where the global type is closed, or by its content type. **Where the global type is `ProblemDetails`** (a middleware that answers with the framework's problem), the client does not tell the two apart: the arm has both, untold, with `SW2038`, and the backend can write a member that tells them apart ([A plain problem or a validation problem](#a-plain-problem-or-a-validation-problem)). Where the action declares a 400 of its own as well, the arm has all three bodies. Every other operation, and every operation of a backend that turns the validation response off or replaces it, has the global type alone, unless the entry says `scope: answered` ([below](#only-where-the-status-is-answered-scope)): then an operation without a 400 of its own gets none.
- **The success stays as it is.** In .NET a global arm is a case of the result (`InternalServerError(ErrorInfo? Value)`), and `EnsureSuccess()` still gives the same body and throws an `ApiException` for that case. In TypeScript the global arms join the result, and `ok()` still gives the same body and throws an `ApiError` for them.
- **Detected where it is written:** in the options lambda of `AddControllers`, `AddControllersWithViews`, `AddMvc`, `AddMvcCore`, `AddMvcOptions`, `Configure<MvcOptions>` or `PostConfigure<MvcOptions>`, also in a helper method the lambda calls, with a constant status; `Filters.Insert` is read like `Filters.Add`. A filter SignWeave finds but cannot read is warning `SW2009`, for example one built elsewhere, or a subclass of the attribute that takes anything but a type and a status. Not followed, without a warning: a method group (`AddControllers(Configure)`) and a helper of a helper. A condition around the call is not evaluated: the filter counts as added.

If the backend declares it in a way SignWeave cannot see, or not at all, say the same in `signweave.yaml`. The key replaces the detection, and an empty list declares that there is none:

```yaml
responses:
  global:
    - type: MyApp.Errors.ErrorInfo        # the full name of the type
      statuses: [400, 401, 403, 500]
```

A type name the backend does not have is warning `SW5004`, and so is a generic type, which cannot be named. A status that is no error status has no effect (warning `SW5002`). A status stands in one entry only, since it has one body: one that is listed twice stops the run.

### Only where the status is answered (`scope`)

A middleware that answers some requests with an error does not answer every operation with it in practice, but a global arm gives every operation the status: a 400 for a `GET` and a `DELETE` without input as well, which a caller then has to handle. Where the body only matters for the operations that answer the status anyway, say so with `scope` (#358):

```yaml
responses:
  global:
    - type: Microsoft.AspNetCore.Mvc.ProblemDetails   # a middleware's 400 without errors
      statuses: [400]
      scope: answered      # all (the default) | answered
```

- **`scope: answered`** gives the entry's arm to an operation, status by status, only where the operation answers that status without any entry of `responses.global`:
  - an arm it has: one the action declares (its return type, also a status without a body such as `BadRequest` in `Results<…>`, an annotation on the action or its controller, an API convention, a result type of your own), one authorization derives (401, 403), or model validation's 400 ([above](#400-from-model-validation));
  - or a status a return statement of the action visibly writes, with a constant status: `BadRequest()`, `Unauthorized()`, `NotFound()`, `Conflict()`, `UnprocessableEntity()` of `ControllerBase`, also with a value; `StatusCode(400)`, `StatusCode(400, value)` and `Problem(…, statusCode: 400)`; `new BadRequestResult()`, `new NotFoundObjectResult(value)` and the other MVC result classes of a fixed status, `new StatusCodeResult(400)`; `BadRequest`, `ValidationProblem`, `Unauthorized`, `NotFound`, `Conflict`, `UnprocessableEntity`, `InternalServerError`, `StatusCode(n)` and `Problem(statusCode: n)` of `TypedResults` and `Results`. Read are the action's own return statements, also in an `if`, a conditional, a `switch` expression or an `async` action.
  - **Not read, so it does not count:** a status that is no constant (`StatusCode(status)`), `Problem()` without a status, `ValidationProblem()` of `ControllerBase` (its factory says the status), `Forbid()` and `Challenge()` (the authentication handler says it), a result built in a helper method, a local function, a lambda or a variable, and whatever a filter, a middleware or an exception handler answers. Declare such a status on the action with an annotation (`[ProducesResponseType(400)]`), and the entry applies.
  - **A 401 or 403** takes the entry's body only where authorization derives the arm, as for an entry without the key (section [401 and 403](#401-and-403-from-authorize)): an anonymous action's own `UnauthorizedHttpResult` stays as declared.
- **Where it applies, the arm is the one of an entry without the key:** joined with the operation's own arm, and next to model validation the pair of the plain problem and the validation problem, untold with `SW2038` or told apart by `responses.problemDiscriminator` ([A plain problem or a validation problem](#a-plain-problem-or-a-validation-problem)). **Elsewhere the operation is what it is without the entry.** A `GET` and a `DELETE` without input keep their result without a 400, while an action that returns `BadRequest()` in its code gets the arm:

<!-- illustration: an excerpt of generated types, with the entry above and model validation -->
```ts
rename(id: number, body: BeaconDraft): Promise<ApiResponse<200, Beacon> | ApiResponseOptionalBody<400, ProblemDetails | ValidationProblemDetails> | UnexpectedResponse>;
get(id: number): Promise<ApiResponse<200, Beacon> | UnexpectedResponse>;
remove(id: number): Promise<ApiResponseNoBody<204> | UnexpectedResponse>;
legacy(id: number): Promise<ApiResponse<200, Beacon> | ApiResponseOptionalBody<400, ProblemDetails> | UnexpectedResponse>;
```

- **The middleware can still answer any operation.** Its 400 to an operation without the arm is a status the operation does not declare: it arrives in the catch-all arm, with its status, its text and its JSON (`unexpected: true` in TypeScript, `Unexpected(Status, Body)` in .NET, which `EnsureSuccess()` throws as `ApiException`). Nothing is lost, but it is not typed. Use `scope: answered` where that answer to such an operation is a rare failure, and leave the key out where every operation has to handle it.
- **Judged before any entry is applied:** the order of the entries changes nothing, and one entry with the key does not give another a status to apply to. An entry without the key adds its arm to every operation, as before, also next to entries with the key.
- **Per target:** an operation the target leaves out (`exclude`, `[ClientExclude]`) does not count. A status of the entry that reaches no operation of the target has no effect, which is warning `SW5002` with the entry as subject (`responses.global[i]`, for example `responses.global[0]`) and the statuses named; the entry's type is then not generated for that target, unless something else uses it.
- **Only in `signweave.yaml`:** a response type among MVC's global filters has no such setting, so a filter in the source gives every operation its arm. To limit it, declare the arms in `responses.global`, which replaces the detection of the filters.
- **The key is checked:** a value other than `all` or `answered` (in any case), also a number or several names (`answered, all`), or a list or a mapping, stops the run with the key named ([Configuration](configuration.md)).

A note for backends that also publish OpenAPI: with a global response type, ApiExplorer no longer reports the 200 of an action that returns `ActionResult<T>` without an annotation of its own. SignWeave's clients keep that arm.

## Response annotations (`[ProducesResponseType]`)

When the return type can't describe a response, SignWeave reads the same annotations as MVC's ApiExplorer (and therefore your OpenAPI document). Typical cases are a `ProblemHttpResult`, or an untyped `IActionResult`.

<!-- illustration: annotations that are read -->
```csharp
[HttpGet("{id}")]
[ProducesResponseType<ProblemDetails>(StatusCodes.Status404NotFound)]
public Results<Ok<ItemDto>, ProblemHttpResult> Get(Guid id) => ...;

[HttpDelete("{id}")]
[ProducesResponseType(StatusCodes.Status204NoContent)]
[ProducesResponseType(StatusCodes.Status404NotFound)]   // untyped error: ProblemDetails under [ApiController]
public IActionResult Delete(Guid id) => ...;
```

- **Where:** annotations on the action and on the controller (or its base classes) are read. For the same status, the action's annotations win.
- **Several annotations for one status** are several bodies of its arm (#273): `[ProducesResponseType(typeof(ErrorInfo), 400)]` and `[ProducesResponseType(typeof(string), 400)]` give a 400 that is an `ErrorInfo` or a text, which a client tells apart where it can ([An arm with several bodies](#an-arm-with-several-bodies)). ApiExplorer, and an OpenAPI document built from it, keeps only the last of them.
- **Next to `Results<…>` and `ActionResult<T>`:** for a status the return type declares as well, the annotation joins its arm, since the server writes whatever the action returns: `Results<Ok<Item>, BadRequest<ErrorInfo>>` with `[ProducesResponseType(typeof(string), 400)]` has a 400 that is an `ErrorInfo` or a text, and `Results<Ok<Item>, NotFound>` with `[ProducesResponseType<ErrorInfo>(404)]` a 404 whose `ErrorInfo` is optional (#273). ApiExplorer reports the annotation alone. Two declarations that are one form on the wire are one body, named by the annotation's type, so the usual Swagger-style annotation changes nothing:
  - **A collection of another shape over the same element:** `ActionResult<IEnumerable<Item>>` with `typeof(List<Item>)`, an array next to a list, a set, `IReadOnlyList<T>`, `ICollection<T>`; a dictionary of another shape over the same key and value. A nullable return type (`ActionResult<Item?>`) next to `typeof(Item)` as well.
  - **A declared `object`** (also `dynamic`, `Task<object>`): it says nothing about the body, so the annotation says it, as for `IActionResult`. The other way round, an annotation of `typeof(object)` next to a declared type says nothing either: the declared type is the body. `JsonElement` and `JsonNode`, which the model types as the same any-type, are treated alike.
  - **A structurally identical type:** `ActionResult<Product>` with `typeof(ProductDto)` where both have the same members the server writes, by wire name in any order (a `[JsonPropertyName]` counts as the name), each of the same form, recursively, with the same nullability, the same optionality on the wire and the same enum format (a converter on a member counts); inherited members count, a record and a class may be identical; neither may be polymorphic or have extension data; a generic type only with another use of the same definition. A type only the return type names is then not generated.
  - **Type arguments that differ only in their null:** `ActionResult<Page<string?>>` with `typeof(Page<string>)` is one body, `Page<string?>`, since the null can arrive.
  - **Everything else is two forms**, told apart as any arm with several bodies ([below](#an-arm-with-several-bodies)): by `kind`, or as an untagged union with `SW2004` (and a `JsonElement` in .NET) where nothing tells them apart. A .NET result whose success arm has two forms that the client tells apart has no `EnsureSuccess()`.
- **Untyped annotations:** 200 and 201 take the declared return type. 204 has no body. Another success status (202, 207) takes the declared return type, but the body is optional, since `Accepted()` sends none (#307). An error status takes `[ProducesErrorResponseType]`, otherwise `ProblemDetails` under `[ApiController]`.
- **Untyped annotations on an untyped result** (#321): a return type that declares no body (`IActionResult`, `ActionResult`, `IResult`, `Task<…>` of them, `OkObjectResult`, `CreatedResult`, `JsonResult`, …) has no return type to take. A success annotation without a type (`[ProducesResponseType(200)]`, `[ProducesResponseType(202)]`) names the status, and the body stays the one the action had without it: untyped and optional, read by its content type ([A body nobody declares](#a-body-nobody-declares)), `body?: unknown` in TypeScript, `object? Value` in .NET, where `EnsureSuccess()` returns `object?`. Several such annotations give each of their statuses that body; in .NET they share one `EnsureSuccess()`, since the body is the same (`[ProducesResponseType(200)]` and `[ProducesResponseType(202)]`), and next to a 204 or `typeof(void)` too, where it returns null for the status without a body ([`EnsureSuccess()`](#ensuresuccess)). 204 and `typeof(void)` have no body, and neither has a status that another annotation types (`[ProducesResponseType<Item>(200)]` next to `[ProducesResponseType(200)]`: `Item`). `StatusCodeResult` never writes a body, so its annotated status has none. The body is still untyped, so warning `SW2006` stays and names the statuses. It is read exactly as without the annotation: JSON that does not parse throws (`SyntaxError`, `JsonException`); a file is handed out as a `FileResponse` and holds the response, and with it a connection, until the caller disposes it (.NET) or reads or cancels its stream (TypeScript), also where the call is made only for its effect (`await client.Items.DownloadAsync(id).EnsureSuccess();` keeps a connection; `using var _ = … as IDisposable;` frees it), and with `SocketsHttpHandler.MaxConnectionsPerServer` such responses held, the next call waits; an event stream is let go of, so a .NET call returns at once where it waited until `HttpClient.Timeout` before #321.
- **Untyped results:** `IActionResult`, `ActionResult` and `IResult` say nothing about success. Every client takes any 2xx status as the success and hands out its body untyped ([A body nobody declares](#a-body-nobody-declares), warning `SW2006`). An annotation for a success status replaces that success: with `[ProducesResponseType<ItemDto>(201)]` the result has a 201 arm and no 200 arm, and with `[ProducesResponseType(201)]` a 201 arm with the untyped body. Annotations for error statuses alone leave it, and the warning.
- **A concrete MVC result class as the return type** is read for what the class fixes, never as a body of its own type:
  - **A fixed status and no value** (`OkResult`, `NoContentResult`, `EmptyResult`, `NotFoundResult`, `ConflictResult`, …): that status without a body. For an error status under `[ApiController]` the body is an optional `ProblemDetails`, which the framework writes into such a result.
  - **A fixed status and a value the action hands it** (`OkObjectResult`, `CreatedResult`, `CreatedAtActionResult`, `AcceptedResult`, `NotFoundObjectResult`, …): that status, with the value as an untyped body ([A body nobody declares](#a-body-nobody-declares), #241, #267): `body?: unknown` in TypeScript, `object? Value` in .NET, the parsed JSON, the text or a file, for a success status (`CreatedResult`) as for an error status (`BadRequestObjectResult`, `NotFoundObjectResult`, `ConflictObjectResult`, …). Warning `SW2006` reports it until an annotation declares its type: `[ProducesResponseType<ItemDto>(201)]` on a `CreatedResult`.
  - **A status only the action's code knows** (`ObjectResult`, `JsonResult`, `ContentResult`, `StatusCodeResult`, a redirect, a result class of your own that does not say its response): an untyped result, as above. A result class of your own that says its response through `IEndpointMetadataProvider` adds what it says, as an annotation would ([below](#a-result-type-of-your-own)).
- **`[Produces(typeof(T))]` and `[Produces<T>]`** say what an untyped result writes on success, on the action or on the controller: `IActionResult` with `[Produces(typeof(ItemDto))]` has the body `ItemDto`. They change nothing for an action whose return type says its response (`ActionResult<T>`, `void`, `NoContentResult`): the server writes what the action returns, whatever the attribute names. `[ProducesResponseType]` for a success status wins over it. `[Produces("application/json")]` with content types alone declares nothing, and neither does one for a content type that is no JSON.
- **Not read:** `[ProducesDefaultResponseType]`, and on an action or a controller an attribute of your own: a class derived from `ProducesResponseTypeAttribute`, or another `IApiResponseMetadataProvider`. Its status is set in its constructor, which SignWeave does not run. ApiExplorer lists the status, but the client gets no arm from the attribute, and no warning names the attribute. Only a success status that the action's return statements show is reported, as one the operation does not declare (`SW2024`). Put `[ProducesResponseType]` itself on the action. API conventions are read ([below](#api-conventions)).

## A result type of your own

A result type that is none of the framework's `HttpResults` types (an `IResult` of your own, or an MVC `ActionResult` class) can say its response itself: it implements `IEndpointMetadataProvider`, and its static `PopulateMetadata` adds a `ProducesResponseTypeMetadata`. ASP.NET Core calls it for a controller action's return type, and ApiExplorer, and with it every OpenAPI document, lists what it adds. SignWeave reads it where the source says it unambiguously (#333), and the client gets the arm that `[ProducesResponseType<T>(status)]` on the action would give:

<!-- illustration: a result type that says its response -->
```csharp
public interface ICode { static abstract int Value { get; } }
public sealed class Code422 : ICode { public static int Value => 422; }

public sealed class TypedProblem<TCode, TBody>(TBody body) : IResult, IEndpointMetadataProvider
    where TCode : ICode where TBody : ProblemDetails
{
    // …
    public static void PopulateMetadata(MethodInfo method, EndpointBuilder builder) =>
        builder.Metadata.Add(new ProducesResponseTypeMetadata(TCode.Value, typeof(TBody), ["application/problem+json"]));
}

[HttpPost("{id:int}/allot")]
public Results<Ok<Lantern>, TypedProblem<Code422, ShortageProblem>> Allot(int id, AllotRequest request) => …;
// TypeScript: Promise<ApiResponse<200, Lantern> | … | ApiResponseOptionalBody<422, ShortageProblem> | UnexpectedResponse>
// .NET:       LanternsAllotResult.UnprocessableEntity(ShortageProblem? Value)
```

- **Where it is read,** as the framework reads it (measured on .NET 10): a member of `Results<…>`, also of a `Results<…>` nested in it at any depth (`Results<Results<Ok<Lantern>, TypedProblem<…>>, NotFound>` has the arms of all three), the return type itself, each also in a `Task<…>` or a `ValueTask<…>`, and an MVC result class of your own (`: ActionResult, IEndpointMetadataProvider`). Not behind `IActionResult` (the framework sees the declared type only), and not as the `T` of `ActionResult<T>`, which the framework takes as a value. A nested `Results<…>` is read as its members for the framework's result types as well.
- **What is read:** a `PopulateMetadata` whose body (a block or an expression) is made of statements `builder.Metadata.Add(new ProducesResponseTypeMetadata(status, typeof(T), contentTypes))`, also with named arguments and without content types, next to `ArgumentNullException.ThrowIfNull(…)` of a parameter. It may be an explicit implementation (`static void IEndpointMetadataProvider.PopulateMetadata(…)`), an implementation in a base class (`DerivedShortage : ProblemBase<Code422, ShortageProblem>`, with the base's type arguments), or a partial method, read from its implementing part. Each statement is an arm.
  - **The status** is a constant (`422`, `StatusCodes.Status422UnprocessableEntity`, a `const`, `(int)HttpStatusCode.Conflict`), or a static property whose getter returns a constant (`=> 422`, `{ get => 422; }`, `{ get { return 422; } }`, also in the implementing part of a partial property): a property of a type (`Status`, `Codes.Teapot`), or one that a type parameter reaches (`TCode.Value`, a `static abstract` member), for the type argument at the action.
  - **The body** is `typeof(X)` of a concrete type, or of the type parameters of the type that declares `PopulateMetadata`, with the action's type arguments (`typeof(TBody)` is `ShortageProblem` above, `typeof(List<TBody>)` a list of it). `typeof(void)` is a status without a body. An array over a type parameter (`typeof(TBody[])`) is not read. The type, and what it references (an enum), is generated.
  - **The content type:** the first one counts, as for an annotation: `[ProducesResponseType]` is read for its first content type too.
- **It adds, and takes nothing away.** Every status and every body the operation has without the type's metadata, it has with it; the metadata adds its body to its status. Two things change form: bodies of one status that a client cannot tell apart are one arm with `SW2004`, as for any two such bodies, and a success status of the return type itself replaces the untyped success (below). That is what the server can write: the type's body when the action returns the type, the other bodies of the status when something else answers with it. Where no other source declares the status, the arm is the one `[ProducesResponseType<T>(status)]` on the action gives, and the one ApiExplorer lists. A 400 next to model validation follows [400 from model validation](#400-from-model-validation), an error without a body takes what [status code pages](#empty-errors-filled-by-status-code-pages) write, a [global error body](#one-error-body-for-the-whole-api) joins it, and an [API convention](#api-conventions) still applies. The same annotation as well adds nothing. As the return type itself, the type is read as an untyped result with that annotation: a success status (`TypedOk<T>` with 200) is its success arm; an error status alone leaves the untyped success and `SW2006`.
- **Where it differs from ApiExplorer:** where another source declares the same status, ApiExplorer lists one type for it, and SignWeave keeps both bodies (measured on .NET 10):

  | Next to the type's body | ApiExplorer lists | The client has |
  |---|---|---|
  | `[ProducesResponseType<Refusal>(422)]` on the action or the controller, the type's 422 `ShortageProblem` | 422 `Refusal`; the server writes the `ShortageProblem` | both forms: `ApiResponseWithKind<422, "ShortageProblem", ShortageProblem> \| ApiResponseWithKind<422, "Refusal", Refusal>`, `UnprocessableEntity(ShortageProblem? ShortageProblem, Refusal? Refusal)` |
  | an API convention's 404 `ProblemDetails`, the type's 404 `Refusal` | 404 `ProblemDetails`; the server writes `{"reason":"none"}` | both forms |
  | another member of `Results<…>` of the same status, 422 `ShortageProblem` and 422 `Refusal` | 422 `Refusal` | both forms |

  The server writes the type's body whenever the action returns the type, so a client with the listed type alone would take that body for another. A global filter (`options.Filters.Add(new ProducesResponseTypeAttribute(…))`) and `responses.global` join the type's body in the same way; `[ProducesDefaultResponseType]` gives no arm and changes nothing.
- **A status outside 100–599** (`0`, `999`) is an arm of that status (`Status0`, `Status999` in .NET), as ApiExplorer lists it and as the same annotation gives.
- **What is not read,** with warning `SW2027` that names the operation, the type and the reason: a member of `Results<…>` that does not implement `IEndpointMetadataProvider`, whose responses would otherwise be dropped; a `PopulateMetadata` with any other statement (an `if`, a loop, a local, a helper call), a status that is no constant (a `static readonly` field, a property that computes, an auto-property with an initializer), a type that is no `typeof` as above, an array over a type parameter, content types that are no constants, an object initializer; metadata without a type and a `ProducesResponseTypeAttribute` added as metadata, which ApiExplorer does not list either; a type from a package or a DLL, whose source is not read. Whatever makes the reading fail is a reason as well, and never fails the run. Statements that are read still give their arms. A return type without `IEndpointMetadataProvider` keeps `SW2006` alone, as before. The remedy is the annotation on the action, `[ProducesResponseType<T>(status)]`; since the type's own status is what cannot be read, the warning stays next to it, and a baseline entry accepts it once the annotation covers the type. The other remedy, a `PopulateMetadata` in the form that is read, the message offers only where the backend's source declares the type: not for a type of a package or of the framework, such as `SignOutResult` in `Results<…>`.

## API conventions

An API convention declares the statuses of actions by their name and parameters, so that the actions need no `[ProducesResponseType]` of their own. Since #307 SignWeave reads them, and their statuses are arms of the operation, where ApiExplorer, and an OpenAPI document built from it, lists them:

<!-- illustration: a backend action under an API convention -->
```csharp
[ApiController, Route("api/items"), ApiConventionType(typeof(DefaultApiConventions))]
public class ItemsController : ControllerBase
{
    // DefaultApiConventions.Post: 201 and 400.
    [HttpPost] public ActionResult<Item> Post(Item item) => CreatedAtAction(nameof(Get), new { id = item.Id }, item);
}
```

The client of `Post` has a 200 with an `Item` (the return type), a 201 with an `Item` and a 400 with a `ValidationProblemDetails`, since the action reads a body and the automatic validation applies. Before #307 the 201 was a response the client did not expect.

**When a convention applies.** SignWeave follows ASP.NET Core's rules, checked against a hosted ApiExplorer (`ApiConventionTests`):

- **Only for an `[ApiController]`.**
- **Only for an action without response metadata of its own.** Response metadata is `[ProducesResponseType]`, `[Produces]` with a type, `[ProducesDefaultResponseType]` or any other attribute that implements `IApiResponseMetadataProvider`, on the action, a method it overrides, its controller or a base class. One such attribute switches the convention off for the action. `[Produces("application/json")]` without a type and `[ProducesErrorResponseType]` do not.
- **Not when a global filter adds response metadata** (`options.Filters.Add(new ProducesResponseTypeAttribute(500))`). That switches conventions off for every action. SignWeave sees such a filter where the backend's source adds it in `AddControllers`, `AddMvc` (and their variants such as `AddMvcOptions`), `Configure<MvcOptions>` or `PostConfigure<MvcOptions>`. It does not see one added in an `IConfigureOptions<MvcOptions>` class, in another assembly or through a method group.
- **`[ApiConventionMethod]` on the action** names the convention method, without matching. It wins over `[ApiConventionType]`.
- **Otherwise `[ApiConventionType]`** of the controller and its base classes, the controller's first. Only where none of them has one, the assembly's. For each convention type, its public static methods are tried in the order they are written, and the first that matches applies.
- **A convention method matches** by the action's name: exactly by default, or as `[ApiConventionNameMatch]` says (`Prefix`: `PostItem` for `Post`; `Suffix`; `Any`). Its parameters match the action's one by one, in order: the name the same way, and the type must be assignable to the convention's (by default), or may be any type (`[ApiConventionTypeMatch(Any)]`). A `params` array matches the rest. Otherwise both must have as many parameters.

**An untyped result takes no arm of a convention.** `IActionResult`, `ActionResult`, `IResult` and result classes such as `CreatedResult` stay as they are without a convention: any 2xx is the success, with the body read by its content type ([A body nobody declares](#a-body-nobody-declares)). The action's code decides the status. `IActionResult Delete(int id) => NoContent()` answers 204, although `DefaultApiConventions.Delete` declares 200. ApiExplorer lists the convention's statuses for such an action; the client does not take them. To get typed arms, return a type that says the response (`ActionResult<Item>`, `Results<…>`), or declare the statuses on the action.

**What the bodies are.** As for an annotation without a type ([above](#response-annotations-producesresponsetype)), with ApiExplorer's rule for `typeof(void)`:

| The convention's status | Its body |
|---|---|
| With a type (`[ProducesResponseType(typeof(Receipt), 201)]`) | that type |
| 200 or 201 without a type, or with `typeof(void)` | the return type's success body (`Item` of `ActionResult<Item>`) |
| 204 without a type | none |
| Another 2xx without a type (202) | the return type's success body, optional: `Accepted()` sends none |
| 400 without a type, where the automatic validation applies ([400 from model validation](#400-from-model-validation)) | `ValidationProblemDetails`, with its `errors` |
| Another error status without a type | `[ProducesErrorResponseType]` of the action, the controller or the assembly, otherwise `ProblemDetails` |
| `[ProducesDefaultResponseType]` | no arm: any other status is the catch-all arm already |

- **The return type's own arms stay** next to the convention's, as next to an annotation: the server writes what the action returns. `ActionResult<Item>` under `DefaultApiConventions.Post` keeps its 200.
- **Authorization arms** merge with the convention's by status, as with an annotation (ADR 0017, ADR 0018).
- **The validation 400** is added as for an annotation. Where `[ProducesErrorResponseType]` names another error type, the 400 has both bodies: that type and the `ValidationProblemDetails` ([An arm with several bodies](#an-arm-with-several-bodies)).
- **A type of a referenced assembly** without its source is not generated (ADR 0014): its body is untyped, as for an annotation that names it.
- **In .NET the result gets the convention's arms** (`Created`, `BadRequest`). `EnsureSuccess()` stays where all success arms carry the same body (a 200 and a 201 with `Item`). A convention's 202 without a type has an optional body (`Item?`), and a 204 none: next to a 200 `Item` the result has no `EnsureSuccess()` then, and you switch on the arm ([`EnsureSuccess()`](#ensuresuccess)).

**What SignWeave cannot see.** A convention that declares a typed 204 for an action that answers `NoContent()` makes the client expect a body that never comes. So does `StatusCode(201)`, which writes no body, where the convention declares 201 without a type on `ActionResult<Item>`.
