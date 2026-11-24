[Documentation](../README.md) › Reference

# Responses

What a generated REST method returns, and where its response arms come from: the action's return type, its annotations, the backend's authorization and what the backend declares for the whole API. The guide [Call an endpoint and handle its response arms](../guides/responses.md) shows the code.

## What a REST method returns

An operation's result is built from its response arms: the statuses it declares, each with the body that may come with it.

- **One arm:** the method returns the body itself (`Promise<Order>`, `Task<Order>`), or nothing. A status that is not 2xx throws: an `ApiError` with `status` and `body` in TypeScript, an `HttpRequestException` in .NET.
- **Several arms:** the method returns a status-discriminated result and does not throw for a status (ADR 0013). That is the case for a `Results<Ok<T>, NotFound>` return type, for an operation behind `[Authorize]` (it has a 401 arm, see below), and for every operation once the backend declares global arms.
- **Every other status** arrives in the catch-all arm, with the response's text.
- A failure that is no response still throws: a network error, an abort.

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

## 401 and 403 from `[Authorize]`

The authentication/authorization middleware answers before your action runs, so its 401 and 403 aren't in the action's `Results<…>`. SignWeave derives them from the same metadata ASP.NET evaluates: `[Authorize]` and subclasses of `AuthorizeAttribute` on the action, the controller and its base classes.

- **401 (no body):** added when the endpoint requires authentication.
- **403 (no body):** added as well when there is an authorization requirement: a `Policy`, `Roles`, or a custom `AuthorizeAttribute` subclass. `[Authorize]` alone, or with only `AuthenticationSchemes`, can't produce a 403.
- **`[AllowAnonymous]`:** anywhere, it removes both.
- **Merging:** derived arms merge with your own arms of the same status. A `ForbidHttpResult` in the handler and a derived 403 become one arm.
- **Single-response endpoints become results:** an endpoint that used to return a bare `T` now returns a status-discriminated result, so callers handle 401 explicitly instead of catching an exception.

SignalR hubs are not covered.

### Authorization without an attribute

A fallback policy and `MapControllers().RequireAuthorization(…)` require authorization without any attribute. SignWeave detects both in the backend's source and derives the same arms from them (ADR 0032):

<!-- illustration: backend configuration that is detected -->
```csharp
builder.Services.AddAuthorization(o =>
    o.FallbackPolicy = new AuthorizationPolicyBuilder().RequireAuthenticatedUser().Build());
// or
app.MapControllers().RequireAuthorization("staff");
```

- **A fallback policy** applies to the operations without authorization metadata of their own. An operation under `[Authorize]` is not affected by it, as in ASP.NET Core.
- **`RequireAuthorization` on the controllers** applies to every operation, next to its own attributes: with a policy, an operation under a plain `[Authorize]` gets a 403 arm as well. A route group hands it down: `app.MapGroup("api").RequireAuthorization().MapControllers()` is read like the direct call, also through a local variable. Controllers mapped on a group that comes from another method are warning `SW2009`.
- **`[AllowAnonymous]`** still removes both arms.
- **401 only** when the policy recognisably requires an authenticated user and nothing else: `RequireAuthenticatedUser()` alone, `DefaultPolicy`, `RequireAuthorization()` without arguments. Anything more, also a policy name, gives 401 and 403.
- **A policy built elsewhere** (a variable, a method) is not followed: warning `SW2009`, and no arm is derived from it. Say what it requires in `signweave.yaml`; a key that is present replaces the detection:

```yaml
responses:
  fallbackAuthorization: authenticated     # none | authenticated (401) | policy (401 and 403)
  controllerAuthorization: policy          # what MapControllers().RequireAuthorization(…) requires
```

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
- **`ValidationProblem`:** maps to a 400 whose body is `HttpValidationProblemDetails`, adding a required `errors: { [field]: string[] }`. MVC's `ValidationProblemDetails` is available under that name too.
- **Your own subclasses:** a type like `class OutOfStockProblem : ProblemDetails` inherits the standard members in the client.
- **`ProblemHttpResult`** (`TypedResults.Problem(...)`): its status code is only known at runtime, so it can't be part of the typed result. Prefer status-typed results such as `NotFound<ProblemDetails>` whenever the status is fixed. Otherwise declare the statuses with `[ProducesResponseType<ProblemDetails>(404)]` (see below). Without either, generation warns, and those responses arrive in the catch-all arm.
- **`JsonHttpResult<T>`** (`TypedResults.Json(value, statusCode: …)`): the same holds. It is not read as a 200 response. Name the type in an annotation, `[ProducesResponseType<LoginProblem>(401)]`, and it is the body of that status; without one, generation warns (`SW2001`). For a plain 200 return `Ok<T>`.

The body of an error arm is optional (ADR 0027), because a proxy or CDN in front of the backend can answer the same status with plain text, HTML or nothing. That is why the examples at the top of this page read `result.body?.title` and `notFound.Value?.Title`.

The clients parse an error body only when the response's content type is JSON (`application/json`, `application/problem+json`, …) or absent, and they never throw for a declared error status. 2xx arms keep their required body.

### Empty errors filled by status code pages

With `AddProblemDetails()` and `UseStatusCodePages()` the server writes a `ProblemDetails` into every error response that has no body: an action's `NotFound()`, and the 401 and 403 of the authorization middleware. SignWeave detects the two calls (ADR 0032), and every error arm without a body then has an optional `ProblemDetails` body: `{ status: 404 }` becomes `{ status: 404; body?: ProblemDetails }`, and `NotFound` becomes `NotFound(ProblemDetails? Value)`.

- **Optional,** because the middleware only fills what passes it. Registered behind `UseAuthorization()`, it never sees that middleware's 401.
- **An arm with a body stays as it is,** and so does an arm from a global declaration (below).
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

- **Every operation gets these arms** (global arms), typed with the declared body. The example declares one status; for a 400 the arm is `{ status: 400; body?: ErrorInfo }` and `BadRequest(ErrorInfo? Value)`. Both forms of the attribute are read: `new ProducesResponseTypeAttribute(typeof(ErrorInfo), 400)` and `new ProducesResponseTypeAttribute<ErrorInfo>(400)`.
- **401 and 403 are different:** they never add an arm. They give their body to the arm that `[Authorize]` derives (see above), so an anonymous operation has no 401 or 403 arm, and an operation under a plain `[Authorize]` has a typed 401 and no 403.
- **Error statuses only:** a global arm is declared for 400 to 599. A response type added globally for another status is not applied (warning `SW2009`).
- **An arm the action declares itself wins:** for a status in its return type (`BadRequest<OwnError>`) or in an annotation on the action or its controller, the global declaration does not apply. Nothing is merged. One exception: an action under `[Authorize]` that answers 401 or 403 itself without a body (`UnauthorizedHttpResult`, `ForbidHttpResult`) shares the arm of the middleware's 401 or 403, which has the global body.
- **A global 400 claims every 400 of an operation,** also the automatic validation response of `[ApiController]`, which is a `ValidationProblemDetails` and is then read as the global type. If the backend keeps that response, give it the same type (`ApiBehaviorOptions.InvalidModelStateResponseFactory`) or leave 400 out of the global declaration for now (#214).
- **Without a global 400, the automatic validation response is declared nowhere** (#214): in a result with several arms it arrives in the catch-all arm, and a method with one arm throws for it. An action that declares its own 400 (`ValidationProblem`, `BadRequest<T>`) has the arm.
- **Every operation then returns a status-discriminated result, never a bare value.** An operation that returned `Promise<Order>` / `Task<Order>` and threw on an error status returns a result with a 200 arm and the global arms. A global 401 or 403 alone does not have this effect.
- **Detected where it is written:** in the options lambda of `AddControllers`, `AddControllersWithViews`, `AddMvc`, `AddMvcOptions` or `Configure<MvcOptions>`, also in a helper method the lambda calls, with a constant status; `Filters.Insert` is read like `Filters.Add`. A filter SignWeave finds but cannot read is warning `SW2009`, for example one built elsewhere, or a subclass of the attribute that takes anything but a type and a status. Not followed, without a warning: a method group (`AddControllers(Configure)`) and a helper of a helper. A condition around the call is not evaluated: the filter counts as added.
- **A type named `ApiError`** clashes with the TypeScript runtime's own `ApiError` (see [Name collisions](configuration.md#name-collisions)); name it otherwise or use `[ClientRename]`.

If the backend declares it in a way SignWeave cannot see, or not at all, say the same in `signweave.yaml`. The key replaces the detection, and an empty list declares that there is none:

```yaml
responses:
  global:
    - type: MyApp.Errors.ErrorInfo        # the full name of the type
      statuses: [400, 401, 403, 500]
```

A type name the backend does not have is warning `SW5004`, and so is a generic type, which cannot be named. A status that is no error status has no effect (warning `SW5002`).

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

- **Where:** annotations on the action and on the controller (or its base classes) are read. For the same status, the action's annotation wins.
- **Precedence over `Results<…>`:** for a status an annotation declares, the annotation replaces the arm from `Results<…>`.
- **Untyped annotations:** a success status takes the declared return type. An error status takes `[ProducesErrorResponseType]`, otherwise `ProblemDetails` under `[ApiController]`.
- **Untyped results:** `IActionResult`, `ActionResult` and `IResult` say nothing about success, so the client expects status 200 without a body (warning `SW2006`). An annotation for a success status replaces that 200: with `[ProducesResponseType<ItemDto>(201)]` the result has a 201 arm and no 200 arm. Annotations for error statuses alone leave it, and the warning.
- **A concrete MVC result class as the return type** is read for what the class fixes, never as a body of its own type:
  - **A fixed status and no value** (`OkResult`, `NoContentResult`, `EmptyResult`, `NotFoundResult`, `ConflictResult`, …): that status without a body. For an error status under `[ApiController]` the body is an optional `ProblemDetails`, which the framework writes into such a result.
  - **A fixed status and a value the action hands it** (`OkObjectResult`, `CreatedResult`, `CreatedAtActionResult`, `AcceptedResult`, `NotFoundObjectResult`, …): that status, and the body is not known (warning `SW2006`) until an annotation declares it: `[ProducesResponseType<ItemDto>(201)]` on a `CreatedResult`.
  - **A status only the action's code knows** (`ObjectResult`, `JsonResult`, `ContentResult`, `StatusCodeResult`, a redirect, a result class of your own): an untyped result, as above.
- **`[Produces(typeof(T))]` and `[Produces<T>]`** say what an untyped result writes on success, on the action or on the controller: `IActionResult` with `[Produces(typeof(ItemDto))]` has the body `ItemDto`. They change nothing for an action whose return type says its response (`ActionResult<T>`, `void`, `NoContentResult`): the server writes what the action returns, whatever the attribute names. `[ProducesResponseType]` for a success status wins over it. `[Produces("application/json")]` with content types alone declares nothing, and neither does one for a content type that is no JSON.
- **Not read:** `[ProducesDefaultResponseType]` and API conventions.

**Not covered yet:** attributes that implement only `IAuthorizationRequirementData` derive no 401 or 403 (#119).
