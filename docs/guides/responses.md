[Documentation](../README.md) › Guides

# Call an endpoint and handle its response arms

An action can answer in more than one way: with its result, with a 404, with a validation error, with a 401 before it even runs. A generated method has a **response arm** for each status the operation is known to answer with, each typed with its own body, and a **catch-all arm** for every other status. This guide shows how to handle them.

The backend of the examples:

<!-- snippet: tests/SignWeave.Docs.Tests/Backend/Notebook.cs#types -->
```csharp
public sealed record Note(int Id, string Title, string? Text, NoteColor Color);

public sealed record NoteDraft(string Title, string? Text = null, NoteColor Color = NoteColor.Plain);

public enum NoteColor { Plain, Yellow, Red }

public sealed record Page<T>(IReadOnlyList<T> Items, int Total);
```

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

The controller is under `[Authorize]`, so every operation also has a 401 arm that no action declares ([where arms come from](../reference/responses.md)).

## What a method returns

- **TypeScript, Vue, React:** every method returns a result that carries the status, also one with a single arm. It does not throw for a status. It throws for a failure without a response, such as a network error or an abort, and for a success body that breaks its declared shape: no body, invalid JSON, or a JSON `null` where none is allowed ([A response that may be null](../reference/responses.md#a-response-that-may-be-null)). To get just the body, or an error, pass the call to `ok()` ([below](#the-value-or-an-error)).
- **.NET:** every method returns a result as well, also one with a single arm. It does not throw for a status. To get just the body, or an exception, call `EnsureSuccess()` on the task ([below](#the-value-or-an-exception)).

The rule is in [What a REST method returns](../reference/responses.md#what-a-rest-method-returns). `Get` above has three arms: 200, 404, and 401 from `[Authorize]`.

## TypeScript, Vue, React

The result is a union of objects with a `status`. Rule out the catch-all arm first, then branch on the status:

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

- **`unexpected` comes first.** The catch-all arm has `status: number`, which overlaps every declared status. Once `result.unexpected` is ruled out, `result.status` narrows the union, and `result.body` has the type of that arm.
- **The body of an error arm is optional** (`result.body?.title`). A proxy in front of the backend can answer the same status with plain text or nothing; the client then reports the status without a body instead of failing to parse it.
- **The body of a 2xx arm is required** where the action declares its type. It is optional (`body?`) where nothing declares it ([A body nobody declares](../reference/responses.md#a-body-nobody-declares)) or where the action can answer the same status without one, as with `Results<Ok<Note>, Ok>`. It may be `null` where the action's return type may be. An arm that never has a body, such as a 204, has no `body`.

An arm with a typed error body, here the validation errors of a 400:

<!-- snippet: tests/SignWeave.Docs.Tests/Examples/typescript/responses.ts#validation -->
```ts
export async function addNote(notes: NotesClient, title: string): Promise<Note | string[]> {
    const result = await notes.create({ title, color: "yellow" });

    if (!result.unexpected && result.status === 201) return result.body;
    if (!result.unexpected && result.status === 400) {
        // HttpValidationProblemDetails: the messages per field.
        return result.body?.errors["title"] ?? ["The note was refused."];
    }
    throw new Error(`POST /notes answered ${result.status}`);
}
```

`{ title, color: "yellow" }` is a `NoteDraft`: `text` and `color` have defaults in the backend, so a request may leave them out, and the enum is the string the server's converter writes.

### The value or an error

Often a caller wants the body of a success and nothing else. `ok()` takes the call and gives its success body. Every other arm becomes an `ApiError`:

<!-- snippet: tests/SignWeave.Docs.Tests/Examples/typescript/responses.ts#ok -->
```ts
import { ok } from "./generated/runtime/http-adapter";

export async function noteTitle(notes: NotesClient, id: number): Promise<string> {
    const note = await ok(notes.get(id));       // Note; a 404, a 401 or any other status throws an ApiError
    return note.title;
}
```

- **Success is a declared arm with a 2xx status.** With several success arms the type is the union of their bodies. An arm without a body gives `undefined`.
- **The catch-all arm always throws,** also with a 2xx status: nothing says what its body is.
- **An action that says nothing about its success** (`IActionResult` or `IResult` without an annotation for it, warning `SW2006`) succeeds with any 2xx status. `ok()` gives its body as `unknown`, and `undefined` for a 204 ([A body nobody declares](../reference/responses.md#a-body-nobody-declares)).
- **An action that answers a success status it does not declare** gets warning `SW2024` when generating. Say the action is `ActionResult<Item>` and returns `CreatedAtAction(…)`. Its 201 arrives in the catch-all arm, so `ok()` throws for it. The warning names the call and ends with the annotation to add, such as `[ProducesResponseType(typeof(Item), 201)]`. Under an API convention, declare all the action's statuses on the action: an annotation on the action switches the convention off ([A success status the operation does not declare](../reference/responses.md#a-success-status-the-operation-does-not-declare)).
- **The type comes from the call.** There is no type argument to write, so `queryFn: () => ok(client.rest.notes.get(id))` works as it is.
- **A new error arm changes nothing here.** When the backend adds a 404 or a global arm, the body's type stays the same.

`expectStatus()` keeps the arms of the statuses you name and throws an `ApiError` for every other arm:

<!-- snippet: tests/SignWeave.Docs.Tests/Examples/typescript/responses.ts#expect-status -->
```ts
import { expectStatus } from "./generated/runtime/http-adapter";

export async function noteOrNothing(notes: NotesClient, id: number): Promise<Note | undefined> {
    const result = await expectStatus(notes.get(id), 200, 404);   // a 401 or any other status throws an ApiError
    return result.status === 200 ? result.body : undefined;
}
```

- **Only a declared status can be named.** `expectStatus(notes.get(id), 200, 500)` does not compile, because `Get` has no 500 arm. For an action that says nothing about its success, any 2xx status can be named, and only the ones you name get through.
- **The catch-all arm always throws,** whatever its status.
- **It works next to a test framework.** The name is not `expect`, so a test file can import it together with the `expect` of Vitest, Jest or Playwright.

An `ApiError` has the `status` and the arm that arrived as `response`: a declared arm with its typed body, or the catch-all arm with the text. `problem` and `validationErrors` say what to show for it, whatever operation failed ([One error display](#one-error-display-for-the-whole-application)). `isErrorOf` checks that an error is an `ApiError` and types `response` with the arms of one method:

<!-- snippet: tests/SignWeave.Docs.Tests/Examples/typescript/responses.ts#api-error -->
```ts
import { isErrorOf } from "./generated/runtime/http-adapter";

export async function titleOrReason(notes: NotesClient, id: number): Promise<string> {
    try {
        return await noteTitle(notes, id);
    } catch (e) {
        if (!isErrorOf<typeof notes.get>(e)) throw e;   // mostly no response: the network, an abort
        const response = e.response;                    // the arm that arrived
        if (response.unexpected) return `HTTP ${response.status}: ${response.body}`;
        if (response.status === 404) return response.body?.title ?? "Not found";   // ProblemDetails
        return "Sign in first.";                         // 401
    }
}
```

- **`isErrorOf` cannot see which call threw.** It only checks that the error is an `ApiError`, of this client or of another generated one. Use it where one call can have thrown.
- **`ApiError<ResponseOf<typeof notes.get>>`** is the same type, written out.
- **A response a hook marked as handled** (`onUnauthorized` resolving to `handled`) is thrown all the same; its arm has `handled: true`, and `isHandled(e)` says so, for an error display that skips it ([Handled responses](../reference/http-adapter.md#handled-responses)).
- The client entry point (`client.ts`, `use<Root>Client.ts`) exports `ok`, `expectStatus`, `isErrorOf`, `isHandled` and `ApiError` as well. The decision is [ADR 0040](../adr/0040-results-and-helpers-typescript.md).

### Vue and React

In a component, `rest.notes` of the provided client (`use<Backend>Client()`) is this same client, so the code is the same. The composable or hook of the controller, `useNotesClient()`, hands it out as well; in Vue as a `Ref`, so the call there is `client.value.get(id)`.

## .NET

The result is an abstract record `<Controller><Action>Result` with one nested record per status, and `Unexpected` as the catch-all arm:

The .NET examples of this page are from one file with these `using` lines, next to the implicit usings of an SDK project. The types of the backend are in `Notebook.Client.Contracts`, the clients and result records in `Notebook.Client.Rest`:

<!-- snippet: tests/SignWeave.Docs.Tests/Examples/dotnet/Responses.cs#responses-usings -->
```csharp
using System.Text.Json;
using Notebook.Client;
using Notebook.Client.Contracts;
using Notebook.Client.Rest;
using Reporting.Client;
using Reporting.Client.Rest;
using ApiException = Notebook.Client.ApiException;   // each client has its own; Reporting.Client has one too
using ApiResult = Notebook.Client.ApiResult;         // the same
```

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

- The nested records are named after the status: `Ok`, `Created`, `NoContent`, `BadRequest`, `Unauthorized`, `Forbidden`, `NotFound`, `Conflict` and so on ([the full list](../reference/responses.md#what-a-rest-method-returns)).
- An arm with a body has it in `Value`. The body of an error arm is nullable, for the same reason as in TypeScript. An arm with several bodies that the client can tell apart has no `Value` but one member per body, named after its type ([An arm with several bodies](../reference/responses.md#an-arm-with-several-bodies)).

As a `switch` expression, with the validation errors of the 400:

<!-- snippet: tests/SignWeave.Docs.Tests/Examples/dotnet/Responses.cs#validation -->
```csharp
public static async Task<(Note? Note, string[] Errors)> AddNoteAsync(INotebookClient client, string title)
    => await client.Rest.Notes.CreateAsync(new NoteDraft(title, Color: NoteColor.Yellow)) switch
    {
        NotesCreateResult.Created created => (created.Value, []),
        // HttpValidationProblemDetails: the messages per field.
        NotesCreateResult.BadRequest refused => (null, refused.Value?.Errors.GetValueOrDefault("title") ?? ["The note was refused."]),
        var other => throw new InvalidOperationException($"POST /notes answered {other}"),
    };
```

`Text` may be left out of a request, so the record's parameter defaults to `null` and the call leaves it out; the client then sends no `text` key at all.

### The value or an exception

Often you just want the success body. Call `EnsureSuccess()` on the task. It gives the body, or throws an `ApiException` for every other arm:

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

- **`ApiException` is an `HttpRequestException`.** Code that catches `HttpRequestException` still catches it.
- **It says what arrived:** the status, the headers, the text of the body, and the arm itself in `Result`. `Problem` and `ValidationErrors` say what to show for it, whatever operation failed ([One error display](#one-error-display-for-the-whole-application)).
- **The catch-all arm always throws,** also with a 2xx status: nothing says what its body is.
- **A success without a body** has an `EnsureSuccess()` that returns nothing.
- **Several success arms with the same body** (a 200 and a 201 with a `Note`) share one `EnsureSuccess()`, which gives the body whichever arrived. Several without a body (200 and 204) share a `void EnsureSuccess()`.
- **A result whose success arms differ** (another type or nullability, a typed body next to none) has no `EnsureSuccess()`. Neither has one whose success arm has [several bodies](../reference/responses.md#an-arm-with-several-bodies) that the client can tell apart, nor one without a success arm. Use a `switch` there. In a `switch`, `throw result.ToException()` throws the same exception for the arms you do not handle.
- **A file that `EnsureSuccess()` returns is yours to dispose.** A file in an arm it throws for is disposed already. If you use a `switch` instead, dispose the `FileResponse` of every arm that has one, the error arms too.
- **Coming from a client that returned the value?** Some old calls still compile but no longer throw: `await client.Rest.Notes.DeleteAsync(id);`, `var x = await …`, and `catch (HttpRequestException e) when (e.StatusCode == …)`. Add `.EnsureSuccess()` to each. [Calls that compile but act differently](../reference/responses.md#calls-that-compile-but-act-differently) lists them and shows how to find them.

The details are in [Taking a result apart (.NET)](../reference/responses.md#taking-a-result-apart-net).

## The catch-all arm

A status the operation does not declare (a 502 from a gateway, a 429 from a rate limiter) arrives in the catch-all arm with the response's text. When the response says it is JSON and the text parses, the parsed value is there as well, untyped:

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

## One error display for the whole application

An application often shows errors in one place, whatever call failed. The arms are of no help there: each operation has its own. So the error itself says what most backends answer with, the problem of [RFC 9457](https://www.rfc-editor.org/rfc/rfc9457) (`ProblemDetails`) and the messages per field of a validation problem:

<!-- snippet: tests/SignWeave.Docs.Tests/Examples/typescript/responses.ts#error-display -->
```ts
import { ApiError, isHandled } from "./generated/runtime/http-adapter";

/** What the application shows for an error, whatever operation failed. */
export function messagesOf(error: unknown): string[] {
    if (isHandled(error)) return [];                                                // a hook has dealt with it
    if (!(error instanceof ApiError)) return ["The server could not be reached."];  // mostly no response: the network, an abort

    const { status, problem, validationErrors } = error;
    const messages = Object.entries(validationErrors ?? {}).flatMap(([field, texts]) => texts.map((text) => `${field}: ${text}`));
    return messages.length > 0 ? messages : [problem?.detail ?? problem?.title ?? `The server answered ${status}.`];
}
```

<!-- snippet: tests/SignWeave.Docs.Tests/Examples/dotnet/Responses.cs#error-display -->
```csharp
/// <summary>What the application shows for an error, whatever operation failed.</summary>
public static IReadOnlyList<string> MessagesOf(HttpRequestException error)
{
    if (error is not ApiException answered)
        return ["The server could not be reached."];                                // no response: the network

    if (answered.ValidationErrors is { Count: > 0 } errors)
        return [.. errors.SelectMany(field => field.Value.Select(text => $"{field.Key}: {text}"))];
    return [answered.Problem?.Detail ?? answered.Problem?.Title ?? $"The server answered {answered.Status}."];
}
```

- **`problem` / `Problem`** has `type`, `title`, `status`, `detail` and `instance`, and the other members the server sent: in TypeScript under their own names, in .NET in `Extensions`.
- **`validationErrors` / `ValidationErrors`** has the messages per field, with the keys as the server sent them. It is there only where `problem` is.
- **Both are there for every arm,** a declared one and the catch-all arm, whatever type the operation declares for it.
- **Anything else gives `undefined` (`null` in .NET):** an empty response, plain text, HTML from a proxy, JSON of another shape. Reading them never throws, so the display needs no guard of its own.
- **An error that is no `ApiError`** is mostly a call without a response: the network, an abort. A success body that breaks its declared shape (missing, invalid JSON, or a JSON `null` where none is allowed) throws one too, a `SyntaxError` or a `TypeError`, although the server answered. In .NET it is a `JsonException` or an `InvalidOperationException`, which is no `HttpRequestException`, so a `catch` for `MessagesOf` does not get it.
- **In .NET a result has them too,** so code that does not want an exception reads them from the result of any operation, with its `Status`, its `Headers` and `IsSuccess`:

  <!-- snippet: tests/SignWeave.Docs.Tests/Examples/dotnet/Responses.cs#any-result -->
  ```csharp
  /// <summary>What the application shows for a result, whatever operation it is of; null for a success.</summary>
  public static string? ErrorOf(ApiResult result)
      => result.IsSuccess ? null : result.Problem?.Title ?? $"The server answered {result.Status}.";
  ```

- **A test double has them as well:** `new ApiError({ status: 409, body: problem })`, `new NotesGetResult.NotFound(problem).ToException()`.

[The problem of an error](../reference/responses.md#the-problem-of-an-error) has the exact rule. For an API with an error type of its own, declare that type once for every operation, as the next section shows.

## A global arm

Some errors are written by a middleware, not by an action: an exception handler that answers 500 with the application's error type, for example. Declare that once, as a response type among MVC's global filters, and every operation gets the arm:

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

<!-- snippet: tests/SignWeave.Docs.Tests/Backend/Reporting.cs#reports-controller -->
```csharp
[ApiController, Route("reports")]
public sealed class ReportsController : ControllerBase
{
    [HttpGet("{id:int}")]
    public ActionResult<Report> Get(int id)
        => id == 13 ? throw new InvalidOperationException("Report 13 cannot be built.") : new Report(id, $"Report {id}");
}
```

`Get` declares one response itself. With the global 500 it has two arms, and the result has a case for each:

<!-- snippet: tests/SignWeave.Docs.Tests/Examples/typescript/responses.ts#global-arm -->
```ts
export async function reportTitle(baseUrl: string, id: number): Promise<string> {
    const reports = createReportsClient(createHttpAdapter({ baseUrl }));
    const result = await reports.get(id);

    if (result.unexpected) return `HTTP ${result.status}`;
    if (result.status === 500) {
        // The global arm: declared once for the whole API, typed with its body.
        return `Failed: ${result.body?.message ?? "no details"}`;
    }
    return result.body.title;                                   // Report
}
```

<!-- snippet: tests/SignWeave.Docs.Tests/Examples/dotnet/Responses.cs#global-arm -->
```csharp
public static async Task<string> ReportTitleAsync(IReportingClient client, int id)
    => await client.Rest.Reports.GetAsync(id) switch
    {
        ReportsGetResult.Ok ok => ok.Value.Title,                       // Report
        // The global arm: declared once for the whole API, typed with its body.
        ReportsGetResult.InternalServerError failed => $"Failed: {failed.Value?.Message ?? "no details"}",
        ReportsGetResult.Unexpected unexpected => $"HTTP {unexpected.Status}",
        _ => throw new InvalidOperationException(),
    };
```

- A global arm is declared for error statuses (400 to 599). An arm the action declares itself for the same status is joined with it: the arm has the action's body and the global one, and the client says which arrived where it can tell (`kind`, see [An arm with several bodies](../reference/responses.md#an-arm-with-several-bodies)).
- A global 401 or 403 does not add an arm; it gives its body to the arm that authorization derives.
- If the backend cannot declare it in code, `responses.global` in `signweave.yaml` says the same.

The rules are in [One error body for the whole API](../reference/responses.md#one-error-body-for-the-whole-api).

## Aborting a call

TypeScript: every method takes the options of the call as its last parameter, behind the object with the query and header values where it has one, and `signal` aborts the request. Pass `undefined` for optional parameters before it that you do not need: `orders.list(undefined, { signal })`.

<!-- snippet: tests/SignWeave.Docs.Tests/Examples/typescript/responses.ts#abort -->
```ts
export async function listWithTimeout(notes: NotesClient, milliseconds: number) {
    // The options of the call are the last parameter of every method.
    return notes.list({}, { signal: AbortSignal.timeout(milliseconds) });
}
```

.NET: every method takes a `CancellationToken`.

<!-- snippet: tests/SignWeave.Docs.Tests/Examples/dotnet/Responses.cs#cancel -->
```csharp
public static async Task<NotesListResult> ListWithTimeoutAsync(INotebookClient client, TimeSpan timeout)
{
    // A CancellationToken is the last parameter of every method.
    using var cancellation = new CancellationTokenSource(timeout);
    var everything = new NoteFilter();
    return await client.Rest.Notes.ListAsync(everything, cancellation.Token);
}
```

## See also

- [Responses](../reference/responses.md): where arms come from, error bodies, response annotations.
- [Diagnostics](../diagnostics.md): `SW2001`, `SW2006` and `SW2027` are the warnings for responses SignWeave could not read from an action.
