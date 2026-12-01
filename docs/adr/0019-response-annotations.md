# ADR 0019: Read response annotations with MVC ApiExplorer semantics

Date: 2026-09-26
Status: Accepted

Amends ADR 0013.

## Context

Since ADR 0013, an action's return type is the contract, for example `Results<Ok<T>, NotFound<ProblemDetails>>`. Some responses can't be written into a return type:

- **`ProblemHttpResult`** (`TypedResults.Problem(...)`) has a status that is only known at runtime. ASP.NET gives it no status metadata on purpose (dotnet/aspnetcore#52424).
- **Untyped action results** (`IActionResult`, `ActionResult`, `IResult`) say nothing about their statuses or bodies.

For both, ASP.NET's documented mechanism is response annotations such as `[ProducesResponseType]`, and MVC's ApiExplorer, and with it every OpenAPI document, reads them. SignWeave ignored them, so these responses only showed up in the catch-all arm, and `IActionResult` endpoints came out as an untyped 200.

## Decision

1. **What is read.** The extractor reads, from the action and from the controller and its base classes:
   - `[ProducesResponseType]` in every constructor form, and the named `Type`/`StatusCode` properties;
   - the generic `[ProducesResponseType<T>]`;
   - `[ProducesErrorResponseType]` from the action, the controller chain or the assembly.

   For a status declared on both the action and the controller, the action wins.

   **The type of `[Produces]` (#204).** `[Produces(typeof(T))]`, `[Produces("…", Type = typeof(T))]` and `[Produces<T>]` name a type as well, and ApiExplorer reports it as the 200 response of every action the attribute is on. It is not read as an annotation, because the wire does not follow it (`ProducesTypeTests` asks a real ApiExplorer and a real pipeline):
   - The attribute changes neither the status nor the body. With `[Produces(typeof(Other))]` on a controller, ApiExplorer reports `200: Other` for `ActionResult<Item>`, for `void` and for `NoContentResult`, and the server still writes an `Item`, an empty 200 and a 204. Reading it as an annotation made the client parse a body that is not there, or as another type.
   - **So the type applies only to the placeholder arm of an untyped result** (below): `IActionResult` with `[Produces(typeof(Item))]` has the body `Item` and no `SW2006`. A return type that declares its response wins. A result class that says its status but not its body (`CreatedResult`) keeps the status, with the type as its body.
   - The action's attribute wins over the controller's.
   - **`[ProducesResponseType]` for a success status wins over `[Produces]`,** whatever their order: it names a status and a type, and it is an annotation. ApiExplorer takes whichever of the two is written later; a client must not depend on the order of attributes.
   - A `[Produces]` that names content types only declares nothing, and neither does one that names a content type that is no JSON (`[Produces("text/plain", Type = typeof(string))]`): that body is not what a client parses.
2. **What an annotation's body is.**
   - **Typed:** the annotation's type.
   - **Explicitly `typeof(void)`:** no body.
   - **Untyped success status:** the declared return type (e.g. `T` of `ActionResult<T>`).
   - **Untyped error status:** the default error type:
     - `[ProducesErrorResponseType]` if present;
     - otherwise `ProblemDetails` under `[ApiController]`;
     - otherwise no body.
3. **Precedence, as in MVC's ApiExplorer.** For a status the annotations declare, the annotation replaces the arm derived from `Results<…>`. The result then merges with the authorization-derived arms by status (ADR 0017, ADR 0018).
   **The placeholder arm of an untyped result (#197).** `IActionResult`, `ActionResult` and `IResult` get a 200 arm without a body, because their type declares no response at all. That arm is a placeholder for "some success", not a declaration. When an annotation declares a success status (2xx), the placeholder is dropped, whatever that status is: ApiExplorer reports only what the annotations declare. When the annotations name error statuses only, the placeholder stays and warning `SW2006` keeps reporting it, since nothing says what the action answers on success. A client without any success arm would be of no use.
   **Concrete MVC result classes (#205).** A return type such as `OkObjectResult` or `NoContentResult` was read as a plain value: a 200 arm whose body is the result class itself. A result class is never a body. What it says is taken from the framework's own classes (`MvcResultClassesTests` builds one action for every public result class of MVC and compares with what an instance reports, and asks a hosted backend what is on the wire):
   - **A fixed status and no value** (`OkResult`, `EmptyResult`, `NoContentResult`, `BadRequestResult`, `UnauthorizedResult`, `NotFoundResult`, `ConflictResult`, `UnsupportedMediaTypeResult`, `UnprocessableEntityResult`, and classes derived from them): an arm of that status without a body. Under `[ApiController]` the framework writes a `ProblemDetails` into such a result with an error status (its client error mapping), so there the arm has an optional `ProblemDetails` body.
   - **A fixed status and a value** (`OkObjectResult`, `CreatedResult`, `CreatedAtActionResult`, `CreatedAtRouteResult`, `AcceptedResult`, `AcceptedAtActionResult`, `AcceptedAtRouteResult`, `BadRequestObjectResult`, `UnauthorizedObjectResult`, `NotFoundObjectResult`, `ConflictObjectResult`, `UnprocessableEntityObjectResult`): an arm of that status without a body, because the value is only known at run time. For a success status it is the placeholder arm, with the status the class says, and a success annotation replaces it. `SW2006` reports it until an annotation declares the response: a success annotation, or for an error status one for that status.
   - **Everything else that is or implements `IActionResult` or `IResult`** (`ObjectResult`, `JsonResult`, `ContentResult`, `StatusCodeResult`, the redirects, challenge and sign-in results, views, a class of the backend's own) is an untyped result: the placeholder arm and `SW2006`.
   - File results (ADR 0026) and the `HttpResults` types are unchanged.
4. **`ProblemHttpResult`.** It still produces no arm of its own. The generation warning for it is reported only when no error-status annotation describes the operation; the warning points to both remedies.
   **`JsonHttpResult<T>` (#196).** `TypedResults.Json(value, statusCode: 401)` has a runtime status as well, and ASP.NET gives it no status metadata either. It was read as a 200 response, which typed the 200 arm with the union of the success body and `T` (`SW2004`). It now produces no arm of its own, like `ProblemHttpResult`:
   - When an annotation names the same `T` for a status, the type belongs to that status and to no other. Several annotations may name it for several statuses.
   - When no annotation names `T`, it is not part of the result type and the warning says so. The warning is `SW2001`, generalised from "`ProblemHttpResult`" to "a result with a runtime status": it is the same finding with the same remedies, and a baseline entry for it stays valid.
   - An untyped annotation (`[ProducesResponseType(200)]`) does not name `T`. It takes the declared success body (decision 2), and a `JsonHttpResult<T>` no longer declares one.
   - The constant `statusCode` argument is not read (decision 5).
   - A return type whose variants all have a runtime status (`JsonHttpResult<T>` alone, `Results<ProblemHttpResult, …>`) names no status at all. It gets the same placeholder as an untyped result, 200 without a body, with the same rule: a success annotation replaces it.
5. **Out of scope.**
   - `[ProducesDefaultResponseType]`: a typed catch-all arm has no representation yet.
   - API conventions (`[ApiConventionType]`, `DefaultApiConventions`): they are known to conflict with `Results<>`.
   - Content types.
   - Inferring statuses from `TypedResults.Problem(statusCode: …)` call sites: nothing in ASP.NET does this, and helper methods defeat it.

## Consequences

- **More typed responses:** annotated `IActionResult` endpoints and `ProblemHttpResult` statuses become typed in every target.
- **Output shape changes** for operations that carry annotations.
- **Drift risk:** annotations can drift from what the code actually returns. For fixed statuses, status-typed results such as `NotFound<ProblemDetails>` stay the recommended form, because the compiler keeps them honest.
- **New types in the graph:** types named only in annotations enter the type graph (seeded like return types).

## Addendum (2026-12-01): the placeholder carries the body untyped (#267)

Decision 3 gave the placeholder arm of an untyped result a status without a body. The server writes whatever the action returns all the same: data, text, a file (`return File(bytes, "application/pdf", "a.pdf")`). The TypeScript client left that body unread and returned `{ status: 200 }` or nothing; the .NET client read it as text and handed out nothing. A caller could not reach it.

1. **The placeholder has a body of a type nobody declares:** optional and untyped (`PrimitiveKind.Object`, no new IR), the same as the value of a result class with an error status since #241 (ADR 0013, amendment). That holds for every placeholder: `IActionResult`, `ActionResult`, `IResult`, a result class whose status only the action knows (`ObjectResult`, `JsonResult`, a class of the backend's own), a result class with a success status and a value (`OkObjectResult`, `CreatedResult`, `AcceptedResult`), and a return type whose statuses are all known only at run time (decision 4). A status declared without a type (`[ProducesResponseType(201)]`, `[ProducesResponseType(typeof(void), 200)]`) still has no body: the placeholder's body is no declared success body that such an annotation could take. Neither has a `StatusCodeResult` (`StatusCode(202)`): its status is the action's, but it never writes a body, so its placeholder stays without one.
2. **The clients read it by its content type**, one reader for the success and the error side (`untypedBody` in TypeScript, `ReadUntypedAsync` in .NET):

   | The response | TypeScript `body` | .NET `object? Value` |
   |---|---|---|
   | JSON (`application/json`, `+json`, any charset) | the parsed value, the JSON `null` included | a `JsonElement`, `ValueKind.Null` for the JSON `null` |
   | `text/*` | a `string`, decoded with the charset it names; `""` for an empty one | a `string` |
   | anything else, also no `Content-Type` | the `FileResponse` of a file download | the `FileResponse` of a file download, which the caller disposes |
   | no body: 204, 205, 304, `Content-Length: 0` without a text or JSON type, an empty JSON body, `HEAD` | `undefined` | `null` |
   | `text/event-stream` | `undefined`: not read, since it may never end, and let go of | `null`, the response disposed |
   | JSON that does not parse | a `SyntaxError` on a success status, as a declared success body; no body on an error status (ADR 0027) | a `JsonException`; `null` on an error status |

   An empty `text/plain` body is the empty string, as for an arm declared as a `string`: that is how MVC writes `""` (`UnknownBodyPremiseTests`). A body without a `Content-Type` is a file, because nothing says that its bytes are text; without a `Content-Length` only once a first chunk arrives (the first read of the stream, nothing buffered beyond it), so a response that sends its headers and ends is no body, not an empty file. TypeScript tells a `FileResponse` from parsed JSON with `isFileResponse`, which checks a mark the runtime sets on the objects it makes and JSON cannot carry.
3. **Where the placeholder is the only arm,** the method returns the body itself, as a single success arm with a declared body does: `Promise<unknown>`, `Task<object?>`. Next to other arms it is `{ status: 200; body?: unknown; unexpected?: false }` and `Ok(object? Value)`. Such an arm has one form and no `kind` (ADR 0038). A success status has no global arm and no validation arm, so the placeholder never shares its status with another body.
4. **An error status with an untyped value reads the same way.** It read JSON, else the text; a binary body (a `Stream` value) was decoded as text and mangled. It is now a `FileResponse`. JSON that does not parse there is no body, where it was the text, and a body without a `Content-Type` is a file, where TypeScript gave its text and .NET parsed it as JSON if it could. An arm where such a value meets another body of its status (a global error type) is no arm a client tells apart (ADR 0038, `SW2004`); it is read the same way, as `unknown` and `object?`, where .NET had a `JsonElement`.
5. **`SW2006` stays.** The type is still unknown: a caller gets `unknown` and has to look at it. The message says that the body is handed out untyped.

A body that a method does not read is let go of (#267): an arm declared without a body that the server answers with one all the same, a single success without a body, an event stream. TypeScript cancels it through the response's optional `body` (`discardBody` of the runtime); an adapter without one has nothing to let go of. .NET disposes the response on every path where it does not hand it out. An operation that may hand out its response (a file, an untyped body) is sent with `ResponseHeadersRead`, as one with a file was; `HttpClient.Timeout` then ends with the headers, so every read of a body there takes the cancellation token (the overload with a token where the target has one, else a registration that disposes the response).

**Consequences:** the methods of such actions change their return type (`Promise<void>` becomes `Promise<unknown>`, `Task` becomes `Task<object?>`, an arm gets `body?: unknown`, `Ok` gets `Value`). `UnknownBodyRoundTripTests` in both client families hold this to a hosted backend for every row of the table.

## Addendum (2026-12-01): several bodies of one status are kept (#273)

Decision 1 kept one annotation per status, the first, and decision 3 let it replace the arm the return type declares for its status. Both lost a body the server writes:

- `[ProducesResponseType(typeof(ErrorInfo), 400)]` next to `[ProducesResponseType(typeof(string), 400)]` declared a 400 with an `ErrorInfo` only, the text was dropped; the same for two annotations of a success status.
- `Results<Ok<Item>, BadRequest<ErrorInfo>>` with `[ProducesResponseType(typeof(string), 400)]` declared a 400 with a text only, while the action returns its `BadRequest<ErrorInfo>`: the .NET client read that object as no body.

`TwoAnnotationsRoundTripTests` asks a real ApiExplorer: it keeps one type per status as well, the last annotation's, and the annotation over the return type's result. The wire does not follow it: the server writes what the action returns.

1. **Every annotation of a status on the nearest holder that declares it is read** (the action, else the nearest class of the controller's chain). Their bodies are the bodies of one arm, merged as arms of one status are (ADR 0017), and a client tells them apart where it can (ADR 0038).
2. **An annotation joins the arm the return type declares for its status** (`Results<…>`, `ActionResult<T>`, a typed result) instead of replacing it. An arm of the return type without a body makes the annotation's body optional. The content type an annotation names is the arm's.
3. **What the return type does not declare is still replaced:** the placeholder of an untyped result (decision 3), the untyped value of a result class (`BadRequestObjectResult`, #241), and a declared body of the any-type (`object`, `dynamic`, and `JsonElement` and `JsonNode`, which the model types alike), which says nothing about what is written.
4. **Two declarations that are one form on the wire are one body, the annotation's** (`WireForms`): a collection of any shape (array, list, set, `IEnumerable<T>`, `IReadOnlyList<T>`, `ICollection<T>`) over the same element form, a dictionary of any shape over the same key and value forms, a nullable return type next to the same type, and a structurally identical type: the same members the server writes, by wire name in any order, each of the same form recursively, with the same nullability, the same optionality on the wire and the same enum format, inherited members included; `byte[]` (one Base64 text) is no sequence of bytes. An annotation of `typeof(object)` next to a declared type says nothing and adds no body, neither polymorphic nor with extension data; a generic type only with another use of the same definition whose type arguments are one form each. The annotation names the body because it is what the author states as the contract, and because that keeps the client every operation had before this addendum: a type only the return type names is not generated.

**Why joining, and not replacing as ApiExplorer does:** the server writes what the action returns, whatever an annotation states. A replacing annotation hid a body the action really writes (an `ErrorInfo` of a `BadRequest<ErrorInfo>` was read as no body); joining keeps it. Joining declarations that state the same thing in two ways (the usual Swagger-style annotation that repeats `ActionResult<IEnumerable<T>>` as `typeof(List<T>)`, or a DTO next to an identical entity) would make differences that are none; rule 4 keeps them one. Measured on an ordinary backend with nine such actions: no new warning, no changed signature.

**Consequences:** an arm with several annotations, or with an annotation and a result of the return type that differs on the wire, has several forms: split by `kind` in TypeScript and one member per form in .NET where a client tells them apart, an untagged union with `SW2004` (a `JsonElement` in .NET) where it cannot. A method whose only arm is such a success returns a result instead of its body (ADR 0038, addendum). An arm of the return type without a body, annotated with a type, gets an optional body. ApiExplorer, and an OpenAPI document built from it, reports one of the bodies; the client has all of them. An action-level annotation hides the controller-level one of the same status only, as in ASP.NET Core (`AnnotationJoinTests`).
