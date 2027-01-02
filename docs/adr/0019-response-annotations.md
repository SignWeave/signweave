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
   - API conventions (`[ApiConventionType]`, `DefaultApiConventions`): they are known to conflict with `Results<>`. Read since #307 (addendum below).
   - Content types.
   - Inferring statuses from `TypedResults.Problem(statusCode: …)` call sites: nothing in ASP.NET does this, and helper methods defeat it.

## Consequences

- **More typed responses:** annotated `IActionResult` endpoints and `ProblemHttpResult` statuses become typed in every target.
- **Output shape changes** for operations that carry annotations.
- **Drift risk:** annotations can drift from what the code actually returns. For fixed statuses, status-typed results such as `NotFound<ProblemDetails>` stay the recommended form, because the compiler keeps them honest.
- **New types in the graph:** types named only in annotations enter the type graph (seeded like return types).

## Addendum (2026-12-01): the placeholder carries the body untyped (#267)

Decision 3 gave the placeholder arm of an untyped result a status without a body. The server writes whatever the action returns all the same: data, text, a file (`return File(bytes, "application/pdf", "a.pdf")`). The TypeScript client left that body unread and returned `{ status: 200 }` or nothing; the .NET client read it as text and handed out nothing. A caller could not reach it.

1. **The placeholder has a body of a type nobody declares:** optional and untyped (`PrimitiveKind.Object`, no new IR), the same as the value of a result class with an error status since #241 (ADR 0013, amendment). That holds for every placeholder: `IActionResult`, `ActionResult`, `IResult`, a result class whose status only the action knows (`ObjectResult`, `JsonResult`, a class of the backend's own), a result class with a success status and a value (`OkObjectResult`, `CreatedResult`, `AcceptedResult`), and a return type whose statuses are all known only at run time (decision 4). A status declared without a type (`[ProducesResponseType(201)]`, `[ProducesResponseType(typeof(void), 200)]`) still has no body: the placeholder's body is no declared success body that such an annotation could take. (Changed by the addendum for #321: a success status without a type keeps the untyped body.) Neither has a `StatusCodeResult` (`StatusCode(202)`): its status is the action's, but it never writes a body, so its placeholder stays without one.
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

   > **Amended by [ADR 0040](0040-results-and-helpers-typescript.md) (#292, and #297 for .NET):** every method returns a result, also where the placeholder is the only arm. `ok()` and `EnsureSuccess()` give the body. Where nothing says the success status (`IActionResult`, `IResult`, `ObjectResult`, without an annotation that declares a success), the arm takes every 2xx status that is not declared otherwise: `ApiResponseOptionalBody<SuccessStatus, unknown>` in TypeScript, `Ok(object? Value)` in .NET. A result class that says its status (`CreatedResult`: 201) keeps that status.

4. **An error status with an untyped value reads the same way.** It read JSON, else the text; a binary body (a `Stream` value) was decoded as text and mangled. It is now a `FileResponse`. JSON that does not parse there is no body, where it was the text, and a body without a `Content-Type` is a file, where TypeScript gave its text and .NET parsed it as JSON if it could. An arm where such a value meets another body of its status (a global error type) is no arm a client tells apart (ADR 0038, `SW2004`); it is read the same way, as `unknown` and `object?`, where .NET had a `JsonElement`.
5. **`SW2006` stays.** The type is still unknown: a caller gets `unknown` and has to look at it. The message says that the body is handed out untyped.

A body that a method does not read is let go of (#267): an arm declared without a body that the server answers with one all the same, a single success without a body, an event stream. TypeScript cancels it through the response's optional `body` (`discardBody` of the runtime); an adapter without one has nothing to let go of. .NET disposes the response on every path where it does not hand it out. An operation that may hand out its response (a file, an untyped body) is sent with `ResponseHeadersRead`, as one with a file was; `HttpClient.Timeout` then ends with the headers, so every read of a body there takes the cancellation token (the overload with a token where the target has one, else a registration that disposes the response).

> **Amended on 2026-12-31 (#404, ADR 0040, addendum on the problem of an error):** on an *error* arm declared without a body, TypeScript reads a JSON body for `ApiError.problem` (`keepProblem` of the runtime), and only for that: the arm does not get it. A body that is not JSON, an event stream included, is let go of as decided here, and so is every body of a success arm without one and of a HEAD request.

**Consequences:** the methods of such actions change their return type (`Promise<void>` becomes `Promise<unknown>`, `Task` becomes `Task<object?>`, an arm gets `body?: unknown`, `Ok` gets `Value`). `UnknownBodyRoundTripTests` in both client families hold this to a hosted backend for every row of the table.

## Addendum (2026-12-01): several bodies of one status are kept (#273)

Decision 1 kept one annotation per status, the first, and decision 3 let it replace the arm the return type declares for its status. Both lost a body the server writes:

- `[ProducesResponseType(typeof(ErrorInfo), 400)]` next to `[ProducesResponseType(typeof(string), 400)]` declared a 400 with an `ErrorInfo` only, the text was dropped; the same for two annotations of a success status.
- `Results<Ok<Item>, BadRequest<ErrorInfo>>` with `[ProducesResponseType(typeof(string), 400)]` declared a 400 with a text only, while the action returns its `BadRequest<ErrorInfo>`: the .NET client read that object as no body.

`TwoAnnotationsRoundTripTests` asks a real ApiExplorer: it keeps one type per status as well, the last annotation's, and the annotation over the return type's result. The wire does not follow it: the server writes what the action returns.

1. **Every annotation of a status on the nearest holder that declares it is read** (the action, else the nearest class of the controller's chain). Their bodies are the bodies of one arm, merged as arms of one status are (ADR 0017), and a client tells them apart where it can (ADR 0038).
2. **An annotation joins the arm the return type declares for its status** (`Results<…>`, `ActionResult<T>`, a typed result) instead of replacing it. An arm of the return type without a body makes the annotation's body optional. The content type an annotation names is the arm's.
3. **What the return type does not declare is still replaced:** the placeholder of an untyped result (decision 3), the untyped value of a result class (`BadRequestObjectResult`, #241), and a declared body of the any-type (`object`, `dynamic`, and `JsonElement` and `JsonNode`, which the model types alike), which says nothing about what is written.
4. **Two declarations that are one form on the wire are one body, the annotation's** (`WireForms`): a collection of any shape (array, list, set, `IEnumerable<T>`, `IReadOnlyList<T>`, `ICollection<T>`) over the same element form, a dictionary of any shape over the same key and value forms, a nullable return type next to the same type, and a structurally identical type: the same members the server writes, by wire name in any order, each of the same form recursively, with the same nullability, the same optionality on the wire and the same enum format, inherited members included; `byte[]` (one Base64 text) is no sequence of bytes. An annotation of `typeof(object)` next to a declared type says nothing and adds no body, neither polymorphic nor with extension data; a generic type only with another use of the same definition whose type arguments are one form each. *(Since #320 a type argument has a nullability of its own, and it makes no difference here: `Page<string>` next to `Page<string?>` is one body, `Page<string?>`; in a member of two structurally identical types it has to agree, as any nullability there. See the addendum of 2027-01-02 of [ADR 0002](0002-nullability-optionality-orthogonal.md).)* The annotation names the body because it is what the author states as the contract, and because that keeps the client every operation had before this addendum: a type only the return type names is not generated.

**Why joining, and not replacing as ApiExplorer does:** the server writes what the action returns, whatever an annotation states. A replacing annotation hid a body the action really writes (an `ErrorInfo` of a `BadRequest<ErrorInfo>` was read as no body); joining keeps it. Joining declarations that state the same thing in two ways (the usual Swagger-style annotation that repeats `ActionResult<IEnumerable<T>>` as `typeof(List<T>)`, or a DTO next to an identical entity) would make differences that are none; rule 4 keeps them one. Measured on an ordinary backend with nine such actions: no new warning, no changed signature.

**Consequences:** an arm with several annotations, or with an annotation and a result of the return type that differs on the wire, has several forms: split by `kind` in TypeScript and one member per form in .NET where a client tells them apart, an untagged union with `SW2004` (a `JsonElement` in .NET) where it cannot. A method whose only arm is such a success returns a result instead of its body (ADR 0038, addendum). An arm of the return type without a body, annotated with a type, gets an optional body. ApiExplorer, and an OpenAPI document built from it, reports one of the bodies; the client has all of them. An action-level annotation hides the controller-level one of the same status only, as in ASP.NET Core (`AnnotationJoinTests`).

## Addendum (2026-12-04): API conventions declare responses (#307)

Decision 5 left API conventions out. But some backends declare their statuses only there. Example: `ActionResult<Item> Post(Item item) => CreatedAtAction(…)` under `DefaultApiConventions` answers 201. ApiExplorer, and every OpenAPI document, lists 201 and 400 for it. The generated client had a 200 only, so the 201 was a response it did not expect.

**Now the statuses a convention declares are arms of the operation, where ApiExplorer lists them.** The rules are ASP.NET Core's (`ApiConventionApplicationModelConvention`, `ApiConventionResult`, `ApiConventionMatcher`, `ApiResponseTypeProvider`; the same in release/8.0 and release/10.0). `ApiConventionTests` checks them against a hosted ApiExplorer, status by status, and stays as a permanent test.

1. **When a convention applies.**
   - Only to an action of an `[ApiController]`.
   - Only where the action has no response metadata of its own: no attribute that implements `IApiResponseMetadataProvider` on the action, a method it overrides, its controller or a base class. `[Produces]` without a type does not count, and `[ProducesErrorResponseType]` is no such attribute.
   - Not where a global filter adds response metadata (`options.Filters.Add(new ProducesResponseTypeAttribute(500))`): that switches conventions off for every action. SignWeave reads such a filter in `AddControllers`, `AddMvc` and their variants, and in `Configure<MvcOptions>`, also where `responses.global` is configured.
   - **Not to an untyped result** (`IActionResult`, `ActionResult`, `IResult`, a result class such as `CreatedResult`), although ApiExplorer lists the convention's statuses for it. See "Details", (a).
2. **Which convention method.**
   - `[ApiConventionMethod]` on the action (or on a method it overrides) names the method. It wins, and nothing is matched.
   - Otherwise SignWeave looks at the `[ApiConventionType]` attributes of the controller and its base classes, the controller's first. Only where none has one, it looks at the assembly's. For each convention type, it tries the public static methods in the order they are written. The first that matches applies.
   - A method matches by its name (`[ApiConventionNameMatch]`: `Exact` by default, or `Prefix`, `Suffix`, `Any`) and by its parameters, one by one in order: the name the same way, and the type must be assignable to the convention's (`[ApiConventionTypeMatch]`: `AssignableFrom` by default, or `Any`). A `params` array matches the rest. Otherwise both must have as many parameters. "Assignable" is `Type.IsAssignableFrom`, read from the symbols: the same type, `object`, a base class, an interface (with the variance of its type parameters), `T` into `Nullable<T>`, and arrays of reference types.
3. **What the arms are.** Each `[ProducesResponseType]` of the convention method is read like an annotation on the action (decision 2):

   | The convention's status | ApiExplorer | The arm |
   |---|---|---|
   | with a type | that type | that type |
   | 200 or 201 without a type, or with `typeof(void)` | the return type's | the return type's success body |
   | 204 without a type | no body | no body |
   | another 2xx without a type (202, 207) | no body | the return type's success body, optional (b) |
   | 400 without a type, where the automatic validation applies (ADR 0035) | `ProblemDetails` | `ValidationProblemDetails` (c) |
   | any other error status without a type | `[ProducesErrorResponseType]` of the action, controller or assembly, else `ProblemDetails` | the same |
   | `[ProducesDefaultResponseType]` | the `default` response | no arm (decision 5) |

   **The same body rules now hold for an annotation without a type on the action** (b): a 204 has no body, and another 2xx than 200 and 201 has an optional body. Before, both took the return type's body as required. Then a 204, or an `Accepted()` without a value, made the TypeScript client throw a `SyntaxError` and the .NET client a `JsonException`.

   **How the arms combine with the others:**
   - They join the return type's arms, as annotations do (addendum #273). The return type's own 200 stays.
   - The authorization arms (ADR 0018) merge with them by status (ADR 0017).
   - The automatic validation's 400 (ADR 0035) is added to them as to annotations (`ValidationArms.Add`). Where the convention's 400 is the `ValidationProblemDetails` of (c), it stays as it is. Where `[ProducesErrorResponseType]` names another error type, the 400 has both bodies, that type and the `ValidationProblemDetails`, told apart as any arm with several bodies (ADR 0038). This is not a plain merge by status.
   - A type that only the convention names enters the type graph.
4. **`SW2024` under a convention.** The convention's statuses count as declared, and the message names the convention and the statuses it declares. The old text, that a convention "may" declare the status, stays only where SignWeave provably cannot read the convention:
   - a convention type of `[ApiConventionType]`, or the method that `[ApiConventionMethod]` names, cannot be resolved;
   - the convention method has an attribute derived from `ProducesResponseTypeAttribute`: its status is set in its constructor, which SignWeave does not run.

   In both cases the convention gives no arm, and the message says why.

**The measurement.** `ApiConventionBackends.Main` has 46 actions. It uses `DefaultApiConventions` on the controller, a base class and the assembly, `[ApiConventionMethod]`, conventions of the backend's own for every match rule, response metadata on the action, the controller, a base class and an overridden method, a controller without `[ApiController]`, `[ProducesErrorResponseType]`, untyped results, and annotations without a type. ApiExplorer and SignWeave agree on every status of every action, except these:

| Route | Status | ApiExplorer | SignWeave | Why |
|---|---|---|---|---|
| `POST api/d`, `api/d/async`, `api/d/create`, `api/d/make/{id}`, `api/first`, `api/own/kickoff/{id}`; `PUT api/d/edit/{id}`, `api/d/update/{id}`; `GET api/first/{id}` | 200 | – | `Item` | the return type's own 200 stays (#273) |
| `POST api/own/submit` | 200 | – | `Receipt` | the same |
| `GET api/meta/{id}` | 200 | – | `Item` | an annotation on the controller switches the convention off; the return type's 200 stays next to it (#273) |
| `GET api/d/default/{id}` | 200 | – | `Item` | ApiExplorer replaces it with the `default` response, which gives no arm |
| `GET api/first/{id}`, `POST api/own/kickoff/{id}`, `POST api/annotated/kickoff/{id}` | 202 | no body | `Item`, optional | (b) |
| `DELETE api/d/{id}`, `POST api/d/untyped`, `POST api/own/bulk`, `PUT api/d/{id}`, `PUT api/d/untyped/{id}` | the convention's statuses | listed | – | an untyped result takes no arm of the convention; its success takes any 2xx, as before (a) |

`OnAssembly` (a convention on the assembly, used only where the controller has none), `GlobalFilter` (a global `ProducesResponseType` filter: ApiExplorer lists only its 500) and `WithLibrary` (a convention type read from a referenced assembly's metadata) differ only by the return type's 200. In `WithLibrary` the library's `Problem` type also differs: it is not generated without its source (ADR 0014), so its body is untyped.

**Details:**

- **(a) An untyped result takes no arm of the convention.** Its client takes any 2xx as the success and reads the body by its content type (ADR 0040, addendum #267). The convention's success statuses would take that away: `IActionResult Delete(int id) => NoContent()` under `DefaultApiConventions.Delete`, which declares 200, answers 204, and that 204 would become an unexpected response. Its error statuses would hurt as well: in .NET they turn a method that returns the body (any 2xx is a success) into a result whose success is 200 only (ADR 0040). So the convention would make responses that worked fail, and nothing in the action says which status it really answers. ApiExplorer lists the convention's statuses for such an action; the client does not.
- **(b) A 2xx without a type other than 200, 201 and 204 has an optional body.** The return type says what the body is, but `Accepted()` sends none. ApiExplorer gives no body. A required body would make the client throw on a real response. The same rule now holds for an annotation, together with "204 has no body".
- **(c) A convention's 400 without a type is the `ValidationProblemDetails` of the automatic validation,** where that validation applies to the action and nothing names another error type. The framework writes that body, with its `errors`. `ProblemDetails` would hide the `errors` (in .NET, `.Errors` would not compile). An annotation without a type on the action keeps `ProblemDetails`, as before.
- **(d) A global response-metadata filter switches conventions off.** SignWeave reads it from the source, even where `responses.global` is configured.

**Not seen, or not modelled:**

- A global filter added in an `IConfigureOptions<MvcOptions>` class, in another assembly or through a method group. There SignWeave reads the convention, although the framework does not apply it.
- A convention that declares a typed 204 (`[ProducesResponseType(typeof(Item), 204)]`) for an action that answers `NoContent()`: the arm expects a body that never comes.
- An action that answers a success status with `StatusCode(201)`, which writes no body, where the convention declares 201 without a type on `ActionResult<Item>`: the arm expects an `Item`.

**Consequences:**

- Typed actions under a convention get the arms it declares, in every target. A 201, 202 or 204 that was the catch-all arm (`Unexpected` in .NET) is now a declared arm. Error statuses such as 400 and 404 are declared arms too.
- In .NET, a typed action that had a single arm returned its body (`Task<Item> GetAsync`). Under a convention it has several arms, so it returns a result record (`Task<DefaultGetResult>`) and the caller reads the arm. Since #297 every .NET method returns its result record; `EnsureSuccess()` stays where all success arms carry the same body, such as a 200 and a 201 with `Item` (ADR 0040, addendum).
- Untyped results under a convention keep the output they had.
- An annotation without a type for 204, or for another 2xx than 200 and 201, now gives no body or an optional body, with or without a convention.
- Backends without conventions keep the same output and the same warnings, except for that annotation rule.

## Addendum (2026-12-04): an untyped success annotation keeps the untyped body (#321)

Decision 2 gives an annotation without a type for a success status the declared success body, and the addendum for #267 said that the placeholder's untyped body is none. So `[ProducesResponseType(200)] IActionResult Get(int id) => Ok(item)` had a 200 arm without a body. The server still writes the item: the TypeScript client returned `{ status: 200 }` and let the body go, the .NET client returned nothing. Without the annotation the same action hands out its body untyped. Adding the annotation lost data, and no warning said so.

**The rule.** On a return type that declares no body (the placeholder of decision 3 and of the #267 addendum: `IActionResult`, `ActionResult`, `IResult`, `Task<…>` and `ValueTask<…>` of them, a result class with a success status and a value such as `OkObjectResult` and `CreatedResult`, a result class whose status only the action knows such as `JsonResult`, and a return type whose statuses are all known only at run time), the declared success body of an annotation without a type is the placeholder's: untyped (`PrimitiveKind.Object`) and optional, read by its content type. So:

| Annotation without a type, on such a result | The arm |
|---|---|
| 200, 201, 202, any 2xx but 204 | that status, with the untyped, optional body |
| several of them (200 and 202) | each status with the untyped, optional body |
| 204 | no body (#307) |
| `typeof(void)` for the status | no body |
| another annotation of the same status names a type (`[ProducesResponseType<Item>(200)]`) or `typeof(void)` | what that annotation says; the untyped one adds no body |
| on a `StatusCodeResult` (never writes a body) | no body, as before |
| an error status | the default error body, as before |

Everything else is as before: a success annotation still replaces the placeholder (decision 3), so the operation has the statuses the annotations declare and no longer takes any 2xx (ADR 0040); a typed return type keeps decision 2 and the #307 rules; API conventions still give an untyped result no arm (#307, (a)).

**Measured** against a hosted backend (`UntypedAnnotationRoundTripTests` in both client families, `InlineBackends.UntypedAnnotations`): what the server writes does not depend on the annotation. ".NET" is the result record of #297 (ADR 0040, addendum): the case that arrived, and what `EnsureSuccess()` returns ("none" where the result has no `EnsureSuccess()`).

| Annotation | The action returns | The server writes | TypeScript before | TypeScript now | .NET before | .NET now |
|---|---|---|---|---|---|---|
| `(200)` | `Ok(item)` | 200, JSON | `{ status: 200 }` | `{ status: 200, body: item }` | `Ok()`; `void` | `Ok(JsonElement)`; `object?`: the `JsonElement` |
| `(200)` | `Ok("plain")` | 200, `text/plain` | `{ status: 200 }` | `body: "plain"` | `Ok()`; `void` | `Ok("plain")`; `"plain"` |
| `(200)` | `Ok()` | 200, no body | `{ status: 200 }` | `{ status: 200 }` | `Ok()`; `void` | `Ok(null)`; `null` |
| `(204)` | `NoContent()` | 204 | `{ status: 204 }` | the same | `NoContent()`; `void` | the same |
| `(202)` | `Accepted(item)` | 202, JSON | `{ status: 202 }` | `body: item` | `Accepted()`; `void` | `Accepted(JsonElement)`; the `JsonElement` |
| `(201)`, `Task<IActionResult>` | `Created(…, item)` | 201, JSON | `{ status: 201 }` | `body: item` | `Created()`; `void` | `Created(JsonElement)`; the `JsonElement` |
| `(200)`, `IResult` | `Results.Ok(item)` | 200, JSON | `{ status: 200 }` | `body: item` | `Ok()`; `void` | `Ok(JsonElement)`; the `JsonElement` |
| `(200)`, `OkObjectResult` | `Ok(item)` | 200, JSON | `{ status: 200 }` | `body: item` | `Ok()`; `void` | `Ok(JsonElement)`; the `JsonElement` |
| `(200)`, `(202)` | `Ok(item)` / `Accepted(item)` / `Accepted()` / `Ok()` | 200 JSON / 202 JSON / 202 / 200 | the status only | the status, with `body` where one was written | `Ok()` / `Accepted()`; none | `Ok(object?)` / `Accepted(object?)`, `null` without a body; one `EnsureSuccess()`: `object?` |
| `(200)`, `(204)` | `Ok(item)` / `NoContent()` | 200 JSON / 204 | the status only | `body: item` / `{ status: 204 }` | `Ok()` / `NoContent()`; `void` | `Ok(JsonElement)` / `NoContent()`; `object?`: the `JsonElement` / `null` |
| `(200)`, `(404)` | `Ok(item)` / `NotFound()` | 200 JSON / 404 `ProblemDetails` | the status only / the `ProblemDetails` | `body: item` / the same | `Ok()`; `void` / `NotFound(ProblemDetails)`; `ApiException` | `Ok(JsonElement)`; the `JsonElement` / the same |
| `(typeof(void), 200)` | `Ok(item)` | 200, JSON | `{ status: 200 }` | the same: `typeof(void)` says there is none | `Ok()`; `void` | the same |
| `(200)`, `StatusCodeResult` | `StatusCode(200)` | 200, no body | `{ status: 200 }` | the same | `Ok()`; `void` | the same |
| `(200)` | `NoContent()` | 204 | the catch-all arm | the same | `Unexpected`; `ApiException` | the same |
| `(200)` | `File(bytes, "application/pdf", "a.pdf")` | 200, a file | `{ status: 200 }`, the body let go of | `body`: a `FileResponse` | `Ok()`; `void`, the body let go of | `Ok(FileResponse)`; the `FileResponse`, which the caller disposes |
| `(200)` | a body that never ends (`application/octet-stream`) | 200, written until the client lets go | `{ status: 200 }`, at once, let go of | `body`: a `FileResponse`, at once; the stream is the caller's | `Ok()`, only when `HttpClient.Timeout` ends the call | `Ok(FileResponse)`, at once |
| `(200)` | an event stream (`text/event-stream`) | 200, written until the client lets go | `{ status: 200 }`, at once, let go of | `{ status: 200 }`, at once, let go of | `Ok()`, only when `HttpClient.Timeout` ends the call | `Ok(null)`, at once, let go of |
| `(200)`, `[HttpHead]` | a file | 200, no body | `{ status: 200 }` | the same | `Ok()`; `void` | `Ok(null)`; `null` |
| `(200)` | `ProblemDetails`, status 200, `application/problem+json` | 200, JSON | `{ status: 200 }` | `body`: the parsed JSON | `Ok()`; `void` | `Ok(JsonElement)` |
| `(200)` | `Content("", "application/json")` | 200, empty | `{ status: 200 }` | the same | `Ok()`; `void` | `Ok(null)`; `null` |
| `(200)` | `Content("{oops", "application/json")` | 200, JSON that does not parse | `{ status: 200 }` | throws `SyntaxError` | `Ok()`; `void` | throws `JsonException` |

"Before" is the generator with #297 and without this addendum. Each row of the second part also holds for the same action without the annotation, before and now (`The_Untyped_Body_Under_An_Annotation_Is_Read_As_Without_One` runs both): under the annotation the body is read exactly as it was without one (#267). That has three consequences a caller sees. JSON that does not parse throws (`SyntaxError` in TypeScript, `JsonException` in .NET), where the annotation let it go before. A file is handed out and is the caller's: a call made only for its effect, `await client.X.GetAsync().EnsureSuccess();` in .NET or `await ok(api.x())` in TypeScript, now holds the response, and with it the connection, until the `FileResponse` is disposed or its stream cancelled; with `SocketsHttpHandler.MaxConnectionsPerServer` reached, the next call waits (`A_File_Nobody_Disposes_Holds_Its_Connection`). Without the annotation that was so before. And a body that never ends no longer holds a .NET call until `HttpClient.Timeout`: before, the arm without a body read the content to its end; now an event stream is let go of and anything else is handed out, as without the annotation (`A_Body_That_Never_Ends_Returns_At_Once`). No written body is dropped where the annotation does not say `typeof(void)`; `EnsureSuccess()` throws only for an arm that is no success (404, the undeclared 204) and where the body does not parse. In .NET, (200) and (202) without a type now carry the same body, untyped and optional, so they share one `EnsureSuccess()`. Before, (200) without a body and (202) with an optional empty body differed in optionality and had none. (200) and (204) now differ, the untyped body next to none; by [ADR 0040](0040-results-and-helpers-typescript.md) (addendum of #297) they keep an `EnsureSuccess()`, which returns `object?` instead of nothing: the 200's body, null for the 204. A typed body next to none still has none.

**`SW2006` stays** where such an annotation keeps the untyped body, since the type is still unknown. It names the statuses (`declares the statuses 200 and 202 without a type`) and the remedies `[ProducesResponseType<T>(…)]`, or `typeof(void)` where the action writes no body. Without any success annotation, its remedy is now `[ProducesResponseType<T>(200)]` for a body, and `[ProducesResponseType(204)]` or `[ProducesResponseType(typeof(void), 200)]` where the action writes none, instead of `[ProducesResponseType]`, which would keep the body untyped; for a `StatusCodeResult`, which writes no body, it stays `[ProducesResponseType]`. The message text of the sample backends' warnings changes with it. A `JsonHttpResult<T>` alone keeps `SW2001` and gets no `SW2006`, as before.

**Details:**

- **(a) An untyped annotation next to a typed one of the same status adds no untyped body.** The typed one says what is written; an untyped form next to it would make the arm an untagged union (`SW2004`) of `T` and `unknown`. Before this addendum the untyped one added nothing either.
- **(b) `[Produces(typeof(T))]` next to an untyped success annotation does not type that annotation's body.** `[ProducesResponseType]` for a success status wins over `[Produces]` (decision 1), and the body stays untyped, read by its content type. The reasons, measured (`ProducesTypeTests`): ApiExplorer itself does not settle it. It reports `200: void` where `[ProducesResponseType(200)]` is written last and `200: T` where `[Produces]` is, so the attribute order, which means nothing to a reader, would decide the client's type. And the action is not read: it may write the `T`, text or a file under that status, and only the content type tells which. Before this addendum both orders gave a 200 without a body, never `T`, so no caller read a typed body there; it now gets the body as without the annotation, `unknown` / `object?`, and `SW2006`. `T` as an optional body was rejected as well: it would type a text or a file as `T`, and an `Ok()` without a value, which a required `T` would turn into a throw, is no reason to guess the type.
- **(c) A `JsonHttpResult<T>` alone (a placeholder without `SW2006`) with an untyped success annotation gets the untyped body as well**, as every placeholder does. It is read as parsed JSON; `SW2001` still points to the typed remedy.

**Consequences:** the methods of such actions change their types as the placeholder's did in #267: `Promise<ApiResponseNoBody<200> | …>` becomes `Promise<ApiResponseOptionalBody<200, unknown> | …>`; in .NET a case `Ok()` becomes `Ok(object? Value)`, and `EnsureSuccess()` returns `object?` instead of nothing, also where such a status meets a 204 (null for the 204). Code that relied on `body` being absent, or on `Ok` without a value, has to adapt; so does a call made only for its effect on an action that writes a file (dispose the `FileResponse`, cancel its stream), and one that must not throw for JSON that does not parse. `SW2006` comes back for actions that silenced it with an untyped success annotation. Backends without such annotations keep the same output; the sample backends have none.

## Addendum (2026-12-06): a result type that is none of the framework's says its response (#333)

Decision 3 counted "a class of the backend's own" among the untyped results, and only as the return type itself. As a member of `Results<…>` such a type was dropped without a word: the members of `Results<…>` were mapped by their `HttpResults` name, and any other type gave no arm. A type like this one lost its status and its body, with `--warnings-as-errors` as well:

```csharp
public sealed class TypedProblem<TCode, TBody>(TBody body) : IResult, IEndpointMetadataProvider, …
    where TCode : ICode where TBody : ProblemDetails
{
    public static void PopulateMetadata(MethodInfo method, EndpointBuilder builder) =>
        builder.Metadata.Add(new ProducesResponseTypeMetadata(TCode.Value, typeof(TBody), ["application/problem+json"]));
}

public Results<Ok<Lantern>, TypedProblem<Code422, ShortageProblem>> Allot(int id, AllotRequest request) => …;
```

The client had a 200 and the catch-all arm; with the status 400, the model-validation arm stood in its place, with a required `errors` the server does not send.

**What the framework does (measured on .NET 10, `OwnResultMetadataRoundTripTests`).** ASP.NET Core calls `PopulateMetadata` of a controller action's declared return type, and ApiExplorer, and every OpenAPI document built from it, lists the `ProducesResponseTypeMetadata` it adds:

| Return type | ApiExplorer |
|---|---|
| `Results<Ok<Lantern>, TypedProblem<Code422, ShortageProblem>>`, also in `Task<…>` and `ValueTask<…>` | 200 `Lantern`, 422 `ShortageProblem` |
| `TypedProblem<Code422, ShortageProblem>`, also in `Task<…>` | 422 `ShortageProblem` |
| an MVC class of its own, `: ActionResult, IEndpointMetadataProvider`, also in `Task<…>` | 422 `ShortageProblem` |
| `Results<Ok<Lantern>, X>` with an `X : IResult` without `IEndpointMetadataProvider` | 200 only |
| `IActionResult` that returns such a type | nothing |
| `ActionResult<TypedProblem<…>>` | 200 `TypedProblem<…>`: a value |
| metadata without a type, `new ProducesResponseTypeMetadata(409)` (also 202) | not listed |
| metadata `typeof(void)`, 204 or 410 | listed, without a body |
| `new ProducesResponseTypeAttribute<T>(422)` added as metadata | not listed (it is no `IProducesResponseTypeMetadata`) |
| under `DefaultApiConventions` | the convention's statuses and the type's, both |
| `Results<Results<Ok<Lantern>, TypedProblem<Code422, ShortageProblem>>, NotFound>` | 200, 404, 422: the members of the nested `Results<…>` |
| the implementation in a generic base class (`DerivedShortage : ProblemBase<Code422, ShortageProblem>`), a partial method | 422 `ShortageProblem` |
| `[ProducesResponseType<Refusal>(422)]` on the action or the controller next to the type's 422 `ShortageProblem` | 422 `Refusal` only; the server writes the `ShortageProblem` |
| an API convention's 404 `ProblemDetails` next to the type's 404 `Refusal` | 404 `ProblemDetails` only; the server writes `{"reason":"none"}` |
| two members of `Results<…>` with 422, `ShortageProblem` and `Refusal` | 422 `Refusal` only |
| a status 0 or 999 | listed with that status |

The test pins every row but the annotation on the action, the convention's 404, the two members of one status and the status 0 or 999, which were measured on a hosted backend in the review of #333.

The server writes what the type writes: `422 application/problem+json {"detail":"Too few","shortfall":"Gone"}`.

**Decided:** what such a type says about itself is read where the source says it unambiguously, and everything else gets a warning; never silent. Reading it follows the framework, and the backend needs no change.

1. **Where.** A member of `Results<…>` that is no `HttpResults` type, also of a `Results<…>` nested in it at any depth (whose members the framework lists, and the server answers with; a nested `Results<…>` is read as its members for the `HttpResults` types too), and a return type that is an `IResult` or an `IActionResult` and implements `IEndpointMetadataProvider`, each also in a `Task<…>` or a `ValueTask<…>`. Not behind `IActionResult` and not as the `T` of `ActionResult<T>`, where the framework does not read it either; those keep what they had.
2. **The readable form, and why it is narrow.** The body of `PopulateMetadata` (a block or an expression; an explicit implementation, an implementation in a base class, or the implementing part of a partial method as well) is a list of expression statements, each one of:
   - `builder.Metadata.Add(new ProducesResponseTypeMetadata(status, type, contentTypes))`, where `builder` is a parameter, the arguments positional or named, and `type` and `contentTypes` may be left out;
   - `ArgumentNullException.ThrowIfNull(p)` of a parameter, the guard the framework's own result types write.

   `status` is a compile-time constant, or a static property without an instance whose getter is `=> c`, `{ get => c; }` or `{ get { return c; } }` with a constant `c` (of a partial property, its implementing part): a property of a type (`Status`, `Codes.Teapot`), or, reached through a type parameter (`TCode.Value`, a `static abstract` member), it is the implementation of the type argument at the action. `type` is `typeof(X)`, `X` concrete or built of the type parameters of the type that declares `PopulateMetadata` (substituted with the type arguments as that type sees them from the action: a base class has its own; a type nested in a generic type is the member of its substituted container; not an array over a type parameter); `typeof(void)` is no body. `contentTypes` is `null`, an array or collection expression of constant strings, of which the first counts, as the first content type of `[ProducesResponseType]` does. Such a statement says the same as `[ProducesResponseType<X>(status, contentType)]` on the action, and nothing else that SignWeave has to guess. Every other form can add metadata under a condition, for another status or type, or not at all, and reading it would mean running the backend's code; so it is not read. A statement that is read still gives its arm next to one that is not: the statements are unconditional.
3. **The arm is the annotation's, and it only adds.** A statement that is read is an annotation (`ResponseAnnotations.Read` takes it after the annotations of the action and its controller), so everything follows the rules for annotations: it joins the return type's arm of its status (#273), model validation's 400 is added as for an annotation (ADR 0035), status code pages fill a body that is empty, `SW2004` for bodies a client cannot tell apart, the content type of a file. An annotation that says the same adds nothing (the report's workaround: the same output as the annotation alone, no new warning). It never takes away a status or a body the operation has without it (bodies of one status that cannot be told apart become one arm with `SW2004`, as for any two such bodies): unlike an annotation of the action, it does not switch off the controller's annotation of its status, and whether an untyped success annotation keeps the untyped body is decided by the annotations alone. Where another source declares the same status (an annotation of the action or the controller, a convention, another member of `Results<…>`, a global filter, `responses.global`), ApiExplorer lists one type and the client has both bodies, because the server writes the type's body whenever the action returns the type, and the other when something else answers with the status. That is the one place where SignWeave does not follow ApiExplorer, which describes one body per status. A status outside 100–599 is an arm of that status, as ApiExplorer lists it and as the same annotation gives. As the return type itself, the type is an untyped result with that annotation (decision 3): a success status replaces the placeholder (`TypedOk<Lantern>` with 200 is `200: Lantern`); an error status alone keeps the placeholder and `SW2006`, as `[ProducesResponseType<ShortageProblem>(422)]` on `IActionResult` does. Under an API convention the statuses join the convention's, as ApiExplorer lists both (#307: endpoint metadata does not switch a convention off). The body type and what it references are generated.
4. **Not read, with warning `SW2027`** (subject: the operation; the message names the type and the reason): no `IEndpointMetadataProvider`; any other statement (an `if`, a loop, a local, a `return`, a `try`); a call of another method; a status that is no constant (a `static readonly` field, a getter that computes, an auto-property with an initializer, a type argument that is itself a type parameter); a type that is no `typeof` as above; content types or another argument that are no constants; an object initializer; another metadata class than `ProducesResponseTypeMetadata` (a custom `IProducesResponseTypeMetadata` too); metadata without a type and a `ProducesResponseTypeAttribute` added as metadata, which ApiExplorer does not list either; a `PopulateMetadata` declared in a package or a DLL, whose source is not read; one that adds nothing; and whatever makes the reading fail (an exception of Roslyn, a symbol it cannot build), which is a reason, never a failed run. The message offers a `PopulateMetadata` in the readable form as a remedy only where the backend's source declares it, not for a type of a package or of the framework (`SignOutResult` in `Results<…>`). It is reported for a member of `Results<…>`, and for a return type that implements `IEndpointMetadataProvider` (next to `SW2006`, which speaks of the success only). A return type without the interface keeps `SW2006` alone, as before.

**Details:**

- **(a) `SW2027` stays where an annotation of the action declares a status.** Its subject is a type whose status cannot be read, so SignWeave cannot know which annotation covers it, if any. The message names the statuses the operation declares and says to accept the warning in a baseline once they cover the type. Silencing it by an annotation of any status would make the warning go for an annotation that has nothing to do with the type.
- **(b) Metadata without a type gives no arm,** although `[ProducesResponseType(409)]` on the action would give an untyped one: ApiExplorer does not list it (measured for 202 and 409), so the framework's description of the endpoint has no such status. It gets `SW2027` instead.
- **(c) An unreadable `PopulateMetadata` of a plain return type warns next to `SW2006`.** `SW2006` says that nothing declares the success; it would not say that the type declares statuses ApiExplorer lists and the client lacks.

**Consequences:**

- A backend with such a type gets the arm of its status where that status arrived in the catch-all arm (`Unexpected` in .NET): in TypeScript a new member of the method's union, in .NET a new case of the result record, and a body type that is now generated. Where the status is 400 next to model validation, the arm is now the type's body by the rules of ADR 0035 instead of the validation body alone.
- A type that cannot be read gets `SW2027`, so a warnings baseline gains entries, and `--warnings-as-errors` fails where it passed.
- A `Results<…>` nested in `Results<…>` gets the arms of its members, also where they are all `HttpResults` types; before, it gave no arm at all, without a warning, and its responses arrived in the catch-all arm.
- Where an annotation of the controller declares the status of such a type, the arm has both bodies, so that a client tells them apart where it can (ADR 0038) and `SW2004` may name the arm.
- Nothing changes for a backend without such a type and without a nested `Results<…>`; the sample backends have neither, and their snapshots stay.
