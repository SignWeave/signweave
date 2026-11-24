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
