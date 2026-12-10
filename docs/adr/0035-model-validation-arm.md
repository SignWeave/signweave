# ADR 0035: The automatic 400 of `[ApiController]` is a derived arm

Date: 2026-11-24
Status: Accepted

Amends ADR 0018 and ADR 0032.

## Context

A controller with `[ApiController]` answers a request that model binding refuses with status 400 and a `ValidationProblemDetails` body (`application/problem+json`), before the action runs (#214). No return type and no annotation shows that response, so the generated clients did not know it:

- In a result with several arms it arrived in the catch-all arm, as text.
- A method with one arm threw for it, and the caller had to parse the error's body to show which field was wrong.
- With a global arm for 400 (ADR 0032), or an arm of the action for 400, it was read as that arm's type, which it is not.

It is the same situation as the 401 and 403 of the authorization middleware (ADR 0018): the framework answers, the action never does, and the source says under which conditions.

## What the framework showed

`ModelValidationResponseTests` hosts a backend with one action per kind of parameter and sends each what a client could send. Under `[ApiController]`, with the framework's defaults and nullable reference types on:

| The action reads | Answered with 400 for |
|---|---|
| a body (inferred, or `[FromBody]`), also an optional one | JSON that is malformed or of another shape; `null` or no body where one is needed. No validation attribute is involved. |
| a form | a part that is missing |
| a query object | a member that cannot be converted or fails its validation |
| a `string` that may not be null and has no default value | no value, an empty one and a blank one: the framework requires it. Also in the route, where only a blank one can occur. |
| anything with a validation attribute or `[BindRequired]` | what the attribute refuses |
| a number, a flag, an enum, a `Guid`, a date, from the query, the route or a header, also a nullable one; a collection of these | text that cannot be converted (`abc`, `1.5` for an `int`, a name the enum does not have) |
| a type the backend parses itself (`TryParse`, `IParsable<T>`, a type converter) | text its own code refuses |

Not answered with 400, whatever is sent:

| The action reads | Why |
|---|---|
| nothing, or only what the framework supplies (`CancellationToken`, a service) | nothing is bound |
| a `string?`, or a `string` with a default value | every text is one, and none is fine |
| a collection of strings | without a value it is empty |
| a route value behind a constraint that lets through only what the parameter's type holds (`{id:int}` for an `int`, `{id:guid}` for a `Guid`) | the route does not match another text: that is a 404 |

Three settings change it:

- **Without `[ApiController]`** the action runs with whatever model binding made of the request. Nothing is answered automatically.
- **`ApiBehaviorOptions.SuppressModelStateInvalidFilter = true`** does the same for an `[ApiController]`.
- **`ApiBehaviorOptions.InvalidModelStateResponseFactory`** replaces the response: its status and its body are what the factory's code says.

## Decision

### 1. A derived arm, for the requests that are validated

An operation of a controller with `[ApiController]` whose request is validated has an arm for status 400 with the body `ValidationProblemDetails`, the well-known type (ADR 0016). Like every error arm its body is optional in the generated types and is read without throwing (ADR 0027).

Which operations that is, is a setting with three values, `responses.invalidModelState`:

- **`validation`, the default.** The operation reads at least one of:
  - a body or a form;
  - a query object;
  - a `string` from the query or a header that is not annotated as nullable and has no default value;
  - a parameter with a validation attribute (a class derived from `ValidationAttribute`) or `[BindRequired]`, wherever it is read from, or of a type that validates itself (`IValidatableObject`).
- **`all`.** Everything the first table lists: in addition a value that is only converted from text (a number, a flag, an enum, a `Guid`, a date, a type the backend parses itself, a collection of these), and a required `string` of the route. Not what the second table lists.
- **`none`.** No operation.

### 2. What `validation` leaves out, and why

`validation` leaves out the values that are only converted from text, and the texts of the route. The server answers those with the same 400: `GET /orders/abc` for `Get(int id)` with the template `orders/{id}`, a page size of `1.5`, an enum name that does not exist, a blank route segment. **Under `validation` such a response is no arm:** a method with one arm throws for it (`ApiError`, `HttpRequestException`), and in a result with several arms it arrives in the catch-all arm.

That is a choice against completeness, for two reasons:

- **Who gets it wrong.** A typed client sends a number for a number and a member of the enum for an enum. A value the server cannot convert comes from a bug in the caller (an `int` that holds `NaN`, a cast), not from what a user typed. An exception is the fitting answer to a bug; an arm asks every caller to handle a case that correct code never reaches. A body, a form, a required text and anything under a validation attribute are different: there the server refuses what a user entered, and the caller wants the messages per field.
- **What the arm costs.** An arm is not free where it never occurs: it turns a method that returns its value into one that returns a status-discriminated result, at every call site. Measured, the first version of this record (which had `all` as the only rule) gave the arm to 10 of the sample backend's 19 operations and left 7 of 16 methods returning their value; in a larger backend most methods gained it. Under `validation` it is 5 of 19, and 11 methods return their value. ADR 0018 could say "an arm that never occurs is harmless" because a 401 arm is cheap next to what it describes; here that does not hold.

A backend that wants every possible 400 typed sets `all`.

The rule is decided per parameter, from where it is read and from its type (`ValidationArms.CanBeRefused`). Within `validation` it over-approximates where the source does not say more: a query object counts although all its members may be nullable texts, and validation attributes on the members of a body or of a query object are not looked at, because such a parameter counts already.

### 3. The backend's settings

They are detected like every app-wide setting (ADR 0032, section 1), wherever `ApiBehaviorOptions` is configured in the source:

- `ConfigureApiBehaviorOptions(…)`;
- `Configure<ApiBehaviorOptions>(…)`, `PostConfigure`, `ConfigureAll`, `PostConfigureAll`;
- `AddOptions<ApiBehaviorOptions>().Configure(…)` and `.PostConfigure(…)`;
- a class of the source that implements `IConfigureOptions<ApiBehaviorOptions>`, `IConfigureNamedOptions` or `IPostConfigureOptions`: its `Configure` or `PostConfigure` method.

Each with a lambda or a method group, followed into the helpers it calls as far as every options lambda is, also into a referenced project (whose syntax is read with that project's semantic model).

- `SuppressModelStateInvalidFilter = true`: no arm, and no warning. `= false` changes nothing.
- `InvalidModelStateResponseFactory = …`: what is answered is not known. No arm is derived, and warning `SW2009` with the subject `responses.invalidModelState` says so. Next to a suppressed filter the factory is never called, and nothing is reported.
- `SuppressModelStateInvalidFilter` set to something that is no constant: the same warning, and no arm. A guess could be wrong in either direction.
- **Options configured by code that cannot be read:** a delegate that comes from elsewhere (`Configure(configure)` with a variable), or the options object handed to a method without source (of a package). The same warning, and no arm.

The config key replaces the detection, and with it the warning. `validation` and `all` say that the framework's response is there, also where a factory of the backend's own still writes a `ValidationProblemDetails` with status 400. `none` says that it is turned off, or that a factory writes something else; what a factory writes is then declared like any response of the whole API, as a global arm (ADR 0032).

### 4. Another arm for 400

Where an operation gets the derived arm and has another arm for 400, the status is one arm:

- **An arm of the action without a body** (`BadRequest`) shares the status with the framework's response: one arm whose `ValidationProblemDetails` body is optional (ADR 0017).
- **An arm of the action whose body is `ProblemDetails`, `HttpValidationProblemDetails` or `ValidationProblemDetails`** (`ValidationProblem`, `BadRequest<ProblemDetails>`, an annotation for 400 without a type) stays as declared: it describes the framework's response as well, as its type or a base of it.
- **An arm of the action with another body** (`BadRequest<string>`, `[ProducesResponseType(typeof(ErrorInfo), 400)]`): the server answers 400 with that body or with a `ValidationProblemDetails`, so the arm has both. Letting the action's arm win, as the first version of this record did, typed the framework's answer as the action's type: a TypeScript caller got a `ValidationProblemDetails` object typed `string`, a .NET caller an `ErrorInfo` with none of its members.
- **A global arm for 400** (ADR 0032): the same, the body is the global type or `ValidationProblemDetails`. This is the one place where a global arm is merged; ADR 0032, section 5a, records it. An arm of the action still wins over the global one (ADR 0032, section 4), and is then combined as above. *(Since #261 an arm of the action is joined with the global one instead, and the validation body joins both; ADR 0032, addendum of 2026-11-30.)*

For a body of two types TypeScript has the union, `body?: ErrorInfo | ValidationProblemDetails`. .NET has no union and falls back to `JsonElement?`, as for every status with different bodies (ADR 0017). `SW2004` is not reported: that warning is for different bodies somebody declared for one status, usually by mistake; here both are what the server writes. *(Since [ADR 0038](0038-response-body-forms.md) the client tells the validation problem from another body where it can, and `SW2004` is raised for such an arm only where it cannot.)*

An operation that does not get the derived arm keeps its own or its global 400 as declared.

### 5. Out of scope

- **Bound controller properties.** A property of the controller with `[FromQuery]`, `[FromHeader]`, `[FromRoute]`, `[BindProperty]` or under `[BindProperties]` is bound and validated for every action. Such properties are not modelled: no method has a parameter for them and no arm stands for their 400. Each is reported with warning `SW2022`, which names it.
- The 415 the framework answers for a body with another content type, and the 404 of a route constraint: neither is model validation, and a generated client does not send the former.
- `SuppressMapClientErrors` and `ClientErrorMapping`.
- Minimal APIs and SignalR hubs.
- `SuppressImplicitRequiredAttributeForNonNullableReferenceTypes` is not read: a non-nullable `string` then has an arm that never occurs. A backend with nullable reference types switched off is read correctly, because the compilation says whether a parameter is annotated.

## Consequences

- **The validation response is typed** in every target, with its `errors` per field, for the requests that are validated.
- **Breaking: operations with a body, a form, a query object or a required text change their result type.** An operation with one arm returned its value (`Promise<Order>`, `Task<Order>`) and threw for a status that is not 2xx. It now returns a status-discriminated result, and does not throw for a status. In the sample backends that is 5 of 19 operations and 1 of 3. A backend that wants the former shape sets `responses.invalidModelState: none`, which is then no longer the truth about the wire.
- **A wrong value for a number, an enum or a route segment stays an exception** under the default; `all` makes it an arm (sample backends: 10 of 19, 1 of 3).
- **An own or global 400 with another body is a union** for the operations that get the arm: `JsonElement?` in .NET, where it was the declared type.
- **A backend with a factory of its own gets a new warning** (`SW2009`), which fails a run with `--warnings-as-errors` until the config key says what is answered. A backend with a bound controller property gets `SW2022`.
- **`ValidationProblemDetails` is in most generated clients,** where it was only there when an action named it. A type of the backend with that name collides with the well-known type (ADR 0016); `[ClientRename]` on the backend's type resolves it. The TypeScript family emits the body as one interface with the members of its bases, so only that name is taken there; the .NET client emits the base records as well, so there `HttpValidationProblemDetails` and `ProblemDetails` are taken too.
- **Tested against a hosted backend:** `ModelValidationResponseTests` for what the framework answers, `ModelValidationRoundTripTests` for the .NET and the TypeScript client, whose calls are answered by the real pipeline, `DefaultConfigurationRoundTripTests` for form uploads, query objects, URL values and enum route constraints under the default.

## Addendum (2026-12-06): the typed validation problem under `AddProblemDetails()` (#343)

Section 4 lets an arm of the action whose body is `HttpValidationProblemDetails` stand as declared, because it describes the framework's response as well. That body, the `ValidationProblem` of `HttpResults`, was modelled with a required `errors` (ADR 0016). It is not always there.

`ValidationProblemErrorsTests` asks a hosted backend (.NET 10), without an `Accept` header and with `Accept: */*` (the same answers):

| Answered by | Without `AddProblemDetails()` | `AddProblemDetails()` after `AddControllers()` |
|---|---|---|
| `TypedResults.ValidationProblem(…)` of an action under `[ApiController]`: the return type, in `Results<…>`, in a `Task<Results<…>>` | `application/problem+json`, with `errors` | `application/problem+json`, `type`, `title`, `status`, `traceId`, **no `errors`** |
| the same with extensions | with `errors` and the extensions | the extensions, **no `errors`** |
| the same of an action of a controller without `[ApiController]` | with `errors` | **no body at all**, no content type |
| `Results.ValidationProblem(…)` of an action returning `IResult` | with `errors` | **no `errors`** |
| `ValidationProblem(ModelState)` of `ControllerBase`, with or without `[ApiController]`; the automatic 400 | with `errors` | with `errors` |
| `BadRequest<HttpValidationProblemDetails>`, `BadRequest` of a subclass | `application/json`, with `errors` and the subclass's members | the same |
| `TypedResults.Problem(…)` with extensions | the extensions | the extensions |
| `TypedResults.Problem(…)` with a `ProblemDetails` subclass of the backend | its members | **without its members** |
| `TypedResults.ValidationProblem(…)` of a minimal API endpoint | with `errors` | with `errors` |

`AddProblemDetails()` in a helper of the backend's own, with `CustomizeProblemDetails` (whose extension then appears on every problem), and next to `UseStatusCodePages()` answers like the plain call; the pages do not fill the empty 400 without `[ApiController]` either. What decides is which `IProblemDetailsWriter` writes: a writer of the backend's own registered first writes `errors`, and so does the service when MVC's writer is registered after `DefaultProblemDetailsWriter`, with `[ApiController]` and without it. `AddControllers()` then `AddProblemDetails()` registers `DefaultApiProblemDetailsWriter` first, the reverse order the reverse (both measured). That MVC's writer serialises the object as a plain `ProblemDetails` follows from what arrives (the members of the derived type are gone, the extensions stay), and why nothing is written without `[ApiController]` was not looked into; the framework's source was not read.

The clients before this change: TypeScript typed the body as `HttpValidationProblemDetails` with a required `errors`, which was `undefined`; .NET deserialized `HttpValidationProblemDetails(…, IReadOnlyDictionary<string, string[]> Errors)` with `Errors` null. Both read the empty 400 as an arm without a body. Nothing warned.

**Decision:** where the backend calls `AddProblemDetails()` (found anywhere in the source, as for section 7 of ADR 0032, but without status code pages) and an operation of the client returns the typed `ValidationProblem` (the return type, a member of `Results<…>` at any depth, also in a `Task` or a `ValueTask`), the member `errors` of `HttpValidationProblemDetails` is optional, and warning `SW2029` names each such operation.

- **Modelled as it is: absent, never null.** Not required and `MayBeOmittedByServer`, but not nullable: TypeScript has `errors?: { [key: string]: string[] }`, which a caller can pass where `{ errors?: … }` is expected and narrow with `!== undefined` under `exactOptionalPropertyTypes`. The .NET client has no `undefined` (ADR 0033, section 4), and a missing key arrives as `null` there: its adapter types a reference member of the framework's problem types that the server may leave out as nullable, `IReadOnlyDictionary<string, string[]>? Errors`. Only those types: the general case, a member of the backend's own type, keeps the nullability its source gives it, so no other client changes. No IR change.
- **The framework's hierarchy stays:** `ValidationProblemDetails : HttpValidationProblemDetails : ProblemDetails`, with `errors` declared once, on `HttpValidationProblemDetails`. So MVC's `ValidationProblemDetails` has its `errors` optional as well in such a backend, although MVC writes it with them in every set-up. Code that treats the one as the other keeps working: in .NET the assignment compiles and `is HttpValidationProblemDetails` holds at run time; in TypeScript, whose interfaces have the members of their bases, both are the same shape and assignable either way. Rejected: deriving `ValidationProblemDetails` from `ProblemDetails` with a required `errors` of its own where only the one type loses them, which made the .NET record of `HttpValidationProblemDetails` sealed and broke that code (CS0029, an `is` that turns false without a word, TS2375).
- **For the whole client,** since the types are one: also an operation whose answer keeps its `errors` (`BadRequest<HttpValidationProblemDetails>`, the automatic 400), and a hub method that returns either type. The client works where the errors arrive; it only checks for them.
- **The order of the calls is not read** (read since #368 where both calls are literal in one method, addendum below), and neither is the order of `AddMvcCore()` through `AddMvc()`, `AddRazorPages()` or a helper, which `AddControllers()` stands for here: where `AddProblemDetails()` comes first the errors arrive, the member is optional all the same, and `SW2029` says so; it can be accepted in a baseline.
- **Next to an empty `BadRequest`** (`Results<Ok<T>, BadRequest, ValidationProblem>`) with status code pages, the arm of ADR 0032's addendum of 2026-12-06 (#334) was the pages' `ProblemDetails` next to `HttpValidationProblemDetails`, a union with `SW2004` (`JsonElement?` in .NET). Measured, both answers arrive without `errors` and differ only in the title. Where this rule holds for the operation (`AddProblemDetails()` in the source, the typed `ValidationProblem` in its return type), `HttpValidationProblemDetails` with its optional `errors` is either answer: the arm is that type alone, optional, without `SW2004`. Decided for the operation, not for the client's flag: the arms of an operation are built before the last operation has been read. With `responses.emptyErrorBody: problemDetails` and without `AddProblemDetails()`, the validation problem has its `errors`, and the union stays.
- **Telling the bodies of an arm apart (ADR 0038) by where the answer comes from, not by the type:** the member test takes a member the server always writes, and `errors` is optional in the shared type now. Where the answer of an arm is written with its `errors`, they still count as evidence: a validation problem the action writes as its value (`BadRequest<HttpValidationProblemDetails>`, a subclass of the backend's own, as `application/json`; measured with `errors` in every set-up) and MVC's `ValidationProblemDetails` of model validation, next to another body of the same status (`responses.global`, an annotation). So `Results<Ok<Lamp>, BadRequest<HttpValidationProblemDetails>>` with a global `Lamp` for 400 keeps the forms it had before this rule: `kind: "HttpValidationProblemDetails"` or `"Lamp"`, `BadRequest(HttpValidationProblemDetails? HttpValidationProblemDetails, Lamp? Lamp)`. Where the answer may lack them, they are no evidence: the 400 arm of an operation that returns the typed `ValidationProblem` under the ProblemDetails service (`TypeRegistry.ValidationErrorsMissing`, by reference, as the content type of #269). There the typed validation problem is told apart from another body by its content type, `application/problem+json`, as before. The filled empty 400 of #345 is the arm's only body and needs no test. No IR change.
- **Documented, not told apart:** the same arm where an annotation names `HttpValidationProblemDetails` for 400 as well (`[ProducesResponseType<HttpValidationProblemDetails>(400)]` on an action returning `Results<Ok<Lamp>, ValidationProblem>` next to a `Lamp` of the status). The arm holds one declaration of the type, the annotation's, which says nothing about the content type, and its answer may lack `errors`: nothing tells it from the `Lamp`, so the arm is a union with `SW2004` (`JsonElement?` in .NET), as for any two bodies without evidence; before this rule the errors were taken as evidence there although they do not arrive. Without `AddProblemDetails()` the errors arrive, and the arm has its forms. Drop the annotation, which the return type already says, to have the forms back.
- **Each target's client by its own operations:** the extraction of a target sees only the operations its filter includes (an action excluded for TypeScript only makes the member optional in the .NET client alone), as for the other notes an operation makes on the types of its client.
- **Not covered:** `Results.ValidationProblem` returned as `IResult`, whose return type does not show it, and a `ProblemDetails` subclass sent through `TypedResults.Problem`, which loses its members the same way (`ProblemHttpResult` has no arm of its own; an annotation types it).

Consequences:

- **Breaking** for a backend with `AddProblemDetails()` and such an action: `errors` of both validation problems needs a check (`body.errors?.…`, `Errors?[…]`). A new `SW2029` can fail a run with `--warnings-as-errors`. The arm of `Results<Ok<T>, BadRequest, ValidationProblem>` with status code pages is `HttpValidationProblemDetails` where it was a union. The arm of such an operation with an annotation of `HttpValidationProblemDetails` for 400 next to another body of the status is a union with `SW2004` where it had forms.
- Every other backend generates byte-identical output; the sample backends and the documentation's backends do not call `AddProblemDetails()`.
- **Tested:** `ValidationProblemErrorsTests` (the premise, and the extractor's rule), `ValidationProblemErrorsRoundTripTests` for the .NET and the TypeScript client against the hosted backend, with code of a caller's own that treats one type as the other, under the repository's strict TypeScript options; the forms of an arm with another body: the extractor's rule for each source in `ValidationProblemErrorsTests`, and both families against a hosted backend, where each answer arrives in its own form.

## Addendum (2026-12-06): an empty 400 next to it under status code pages (#345)

Section 4 makes an arm of the action without a body (`BadRequest`) and the derived arm one arm, whose `ValidationProblemDetails` body is optional. Status code pages that write ProblemDetails (ADR 0032, section 7) fill that empty answer, and the addendum of ADR 0032 for #334 left the arm alone: the 400 of model validation is no body of the action.

`EmptyBadRequestErrorsTests` asks a hosted backend (.NET 10) for `Results<Ok<Lantern>, BadRequest> Add(Lantern lantern)` under `[ApiController]`, without an `Accept` header and with `Accept: */*` (the same answers):

| Set-up | `TypedResults.BadRequest()` | model validation's 400 |
|---|---|---|
| `AddProblemDetails()` and `UseStatusCodePages()` | `application/problem+json`: `type`, `title: "Bad Request"`, `status`, `traceId`, **no `errors`** | `application/problem+json` with `errors` |
| `UseStatusCodePages()` alone | `text/plain`, `Status Code: 400; Bad Request` | the same |
| `AddProblemDetails()` alone | no body | the same |
| neither | no body | the same |

- `BadRequest()` of `ControllerBase` (`IActionResult`) and a `BadRequestResult` are written by MVC's client error mapping as a `ProblemDetails` without `errors` in all four set-ups.
- `SuppressModelStateInvalidFilter = true`: the action answers every request, an invalid one too (the filled empty 400). A factory of the backend's own writes what it says (here a `ValidationProblemDetails` with `errors`, without `traceId` and `type`).
- A controller without `[ApiController]` answered `TypedResults.BadRequest()` with no body under both calls, where the same action under `[ApiController]` got the problem. Measured, not explained here.

The clients before this change, with both calls: the arm `ValidationProblemDetails?` held the filled answer; TypeScript had `errors` `undefined` under a required member, .NET `Errors` null in a non-nullable one. Nothing warned.

**Decision:** where status code pages write ProblemDetails (both calls, or `responses.emptyErrorBody: problemDetails`) and an operation of the client has an empty 400 of the action next to the derived arm, with no other body for 400, the member `errors` is optional, through the same flag as under the addendum for #343: declared once, on `HttpValidationProblemDetails`, which `ValidationProblemDetails` derives from, so both types have it optional (TypeScript `errors?:`, .NET `Errors` nullable). The arm stays `ValidationProblemDetails`, optional: no union, no `SW2004`, and no warning. The title tells the two answers apart, and a client reads both.

- **Which empty 400:** an arm of the action without a body, as the arms are built: `BadRequest` of `HttpResults` as the return type or a member of `Results<…>` (also in a `Task`). `BadRequestResult` as the return type is the client error mapping's `ProblemDetails` arm already, which covers the validation problem (section 4). A `BadRequest()` in the code of an `IActionResult` or `ActionResult<T>` is not read: such an action keeps the arm `ValidationProblemDetails` with a required `errors`, and that answer, a `ProblemDetails` in every set-up, arrives in it without them. Not covered here (the addendum for #351).
- **The framework's hierarchy stays** (the addendum for #343): code that treats a `ValidationProblemDetails` as an `HttpValidationProblemDetails` keeps working, in .NET and in TypeScript.
- **`Results<Ok<T>, BadRequest, ValidationProblem>`** is the addendum for #343's: under both calls `HttpValidationProblemDetails` alone, whose `errors` is optional, since neither answer has them on the wire; with the config key and without `AddProblemDetails()`, the union of ADR 0032's addendum for #334 with `SW2004`. This rule changes neither.
- **Telling bodies apart** (the addendum for #343): the filled empty 400 is the only body of its arm, as the rule requires, so no test is needed there. Elsewhere the `errors` of model validation's problem, which arrive, still tell it apart from another body of the status.

Consequences:

- **Breaking** for a backend with status code pages and such an operation: `errors` of both validation problems needs a check, for every operation of the client, hubs included.
- Every other backend generates byte-identical output; the sample backends and the documentation's backends have no status code pages.
- **Tested:** `EmptyBadRequestErrorsTests` (the premise, and the extractor's rule), `EmptyBadRequestErrorsRoundTripTests` for the .NET and the TypeScript client against the hosted backend; the forms of model validation's problem next to another body in `EmptyBadRequestErrorsTests`.

## Addendum (2026-12-08): `BadRequest()` and `Problem()` of MVC in the action's code (#351)

The addendum for #345 left one empty 400 out: a `BadRequest()` of `ControllerBase` that an action returning an `IActionResult` or an `ActionResult<T>` answers. Its return type says nothing about the 400, so the arm is the derived one, `ValidationProblemDetails` with a required `errors`, or the framework's validation problem that an annotation, a convention or a global declaration names for 400. `Problem(statusCode: 400)` of `ControllerBase` arrives there the same way.

`MvcBadRequestErrorsTests` asks a hosted backend (.NET 10) under `[ApiController]`, without an `Accept` header and with `Accept: */*` (the same answers); the rows with `AddProblemDetails()` before `AddControllers()` were measured in a backend of their own, since the test host registers the controllers first:

| Set-up | `return BadRequest();` (`ActionResult<Lantern>`, `IActionResult`), `StatusCode(400)` | model validation's 400 |
|---|---|---|
| neither; `AddProblemDetails()` before or after `AddControllers()`; `UseStatusCodePages()` alone; both | `application/problem+json`: `type`, `title: "Bad Request"`, `status`, `traceId`, **no `errors`** | `application/problem+json` with `errors` |
| a `ClientErrorMapping[400]` of the backend's own | the same, with its `title` and `type` (without both where the entry is removed), **no `errors`** | the same, with its `type` |
| `SuppressMapClientErrors = true` | no body; `text/plain` with `UseStatusCodePages()` alone; no body with both calls where `AddProblemDetails()` comes after `AddControllers()`, the filled problem without `errors` where it comes before | the same |
| `SuppressModelStateInvalidFilter = true` | as in the first row | none: the action answers the invalid request too |
| `InvalidModelStateResponseFactory` | as in the first row | what the factory writes |

- `Problem(statusCode: 400, title: "Taken")` (also `StatusCodes.Status400BadRequest`, by position) answers `application/problem+json` with its own title, **no `errors`**, in every row, `SuppressMapClientErrors` included; a `ClientErrorMapping` gives it its `type`, and its `title` where the call names none. `Problem("taken")` without a status answers 500.
- An annotation (`[ProducesResponseType<ValidationProblemDetails>(400)]`, `typeof(HttpValidationProblemDetails)`, on the action or its controller) changes nothing on the wire.
- `BadRequest(denial)` answers the value as `application/json`; `NotFound()`, `Conflict()`, `Unauthorized()` and `UnprocessableEntity()` are written by the mapping as a `ProblemDetails` of their status. A controller without `[ApiController]` has no mapping: its `BadRequest()` has no body (the pages fill it only where `AddProblemDetails()` comes before `AddControllers()`).

The clients before this change: the arm `ValidationProblemDetails` (or `HttpValidationProblemDetails`, as annotated) held the problem; TypeScript had `errors` `undefined` under a required member, .NET `Errors` null in a non-nullable one. Nothing warned.

**Decision:** where an operation under `[ApiController]` has the derived arm, no body for 400 other than the framework's `ValidationProblemDetails` or `HttpValidationProblemDetails`, and a return statement of the action itself answers a 400 that MVC writes without `errors`, the member `errors` is optional, through the flag of the addenda for #343 and #345, in every set-up. The arm stays as it is: no union, no `SW2004`, no warning.

- **Which answers:** what `AnsweredStatuses` reads for `SW2024`, the action's own return statements (an expression body, the branches of a conditional or a `switch` expression, the return statements of a block, also in an `async` action): `BadRequest()` and `StatusCode(400)` of `ControllerBase` without a value, `new BadRequestResult()`, `new StatusCodeResult(400)`, and `Problem(…)` of `ControllerBase` whose `statusCode` is the constant 400. A helper method, a local function, a lambda, a filter, a variable or a status that is no constant is not read: as for the content type that a return statement writes (ADR 0032, addendum for #334), the code is not analysed, and the arms still come from the return type and the annotations (ADR 0019). Such an action keeps a required `errors`, and the answer arrives without them.
- **Not dependent on the set-up:** the client error mapping writes the problem in every set-up. `SuppressMapClientErrors` is not read; with it the answer is empty or plain text, which the arm reads as an absent body (TypeScript `ApiResponseOptionalBody`, .NET a nullable `Value`), or the pages' problem without `errors`, so the rule is right there too.
- **The framework's validation problem as the arm's body**, from an annotation on the action or its controller, an API convention or a global declaration, is no other body: the problem arrives in it as in the derived arm, and the rule applies.
- **Next to a body of the backend's own** for the status (`[ProducesResponseType<Denial>(400)]`, a global arm), the rule does not apply, as under #345: the arm's forms are told apart by `errors`, which model validation writes, and the problem without them is neither form, so it arrives in the catch-all arm, as before. `[ProducesResponseType(400)]` without a type gives the arm `ProblemDetails`, which covers both answers.
- **#345 next to such an annotation:** `Results<Ok<T>, BadRequest>` with `[ProducesResponseType<ValidationProblemDetails>(400)]` under status code pages has the pages' `ProblemDetails` as a form of its own next to the annotated body (ADR 0032, addendum for #334): a union with `SW2004`. Nothing arrives under a required `errors` there, so the condition of #345 stays as it was.
- **The other empty client errors** (`NotFound()`, `Conflict()`, …) in the code of an untyped result have no arm, before and after: they arrive in the catch-all arm, read by their content type. Not changed here.

Consequences:

- **Breaking** for a backend with such an action, in any set-up: `errors` of both validation problems needs a check, for every operation of the client, hubs included.
- Every other backend generates byte-identical output; the sample backends and the documentation's backends have no such action.
- **Tested:** `MvcBadRequestErrorsTests` (the premise, in the .NET adapter's tests, and the extractor's rule, in the Roslyn tests, with the annotations, the convention and what is not read), `MvcBadRequestErrorsRoundTripTests` for the .NET and the TypeScript client against the hosted backend, with neither call, with both, and with the mapping suppressed, for `BadRequest()` in the derived arm and `Problem(statusCode: 400)` in an annotated one; the union next to an annotation under #345 in `EmptyBadRequestErrorsTests`.

## Addendum (2026-12-08): a `ProblemDetails` subclass through the problem writer (#352)

The addendum on the typed validation problem (#343) left out a `ProblemDetails` subclass of the backend's own that an action hands to the problem writer: it loses its members the same way, a polymorphic one its discriminator, and the framework's validation problems handed to it their `errors`. An arm typed with the subclass (`[ProducesResponseType<FlavorProblem>(409)]` next to `Results<Ok<Lantern>, ProblemHttpResult>`) had its members required: TypeScript had `flavor: string` with `undefined` in it, .NET `string Flavor` with `null`. Nothing warned. Without a declaration of the subclass the status has no arm and arrives in the catch-all arm, which is not wrong.

`ProblemSubclassMembersTests` of the .NET adapter asks a hosted backend (.NET 10) for `class FlavorProblem : ProblemDetails { required string Flavor; int? Heat }`, without an `Accept` header and with `Accept: */*` (the same answers):

| Answered by | Without `AddProblemDetails()` | `AddProblemDetails()` after `AddControllers()` |
|---|---|---|
| `TypedResults.Problem(problem)` of an action under `[ApiController]`: `Results<Ok<T>, ProblemHttpResult>`, `ProblemHttpResult`; `Results.Problem(problem)` as `IResult` | `flavor`, `heat`, the extensions | `type`, `title`, `status`, `traceId`, the extensions, **no `flavor`, no `heat`** |
| the same of a controller without `[ApiController]` | the members | **no body at all** |
| `TypedResults.Problem(problem)` with a subclass of `HttpValidationProblemDetails` | its members and `errors` | **neither** |
| `TypedResults.Problem(…)` with the framework's `HttpValidationProblemDetails` or `ValidationProblemDetails` (422) | `errors` | **no `errors`** |
| `TypedResults.Problem(problem)` with a `HotProblem` of a polymorphic `PolyProblem` (`[JsonDerivedType(typeof(HotProblem), "hot")]`) | `$type`, `taste`, `glow` | **no `$type`, no `taste`, no `glow`** |
| `new ObjectResult(problem)`, `Conflict(problem)`, `StatusCode(409, problem)` of MVC | the members | the members |
| `TypedResults.Conflict(problem)`, `TypedResults.Json(problem, statusCode: 409)` (`application/json`) | the members | the members |
| `TypedResults.Problem("…", statusCode: 409, extensions: …)` | the extensions | the extensions |

Every answer of the problem writer has the content type `application/problem+json`. A call in a helper of the backend's own and status code pages answer like the plain call. With MVC's writer second, the order `AddProblemDetails()` before `AddControllers()` gives, the members and `errors` arrive, but the service's own writer writes the object as its run-time type, so a polymorphic problem arrives with `taste` and `glow` and still without `$type`; with an `Accept` the service's own writer declines (`text/plain`), MVC's writes the plain problem there too. MVC's `DefaultApiProblemDetailsWriter` creates a new `ProblemDetails` from the standard members through the `ProblemDetailsFactory` and copies `Extensions` into it (read in the framework's source this time); without `IApiBehaviorMetadata` (no `[ApiController]`) or with `SuppressMapClientErrors` it writes nothing.

**Decision:** where the backend calls `AddProblemDetails()` (the detection of the addendum of #343), an arm of an operation has a subclass of `ProblemDetails` of the backend's own, or the framework's `HttpValidationProblemDetails` or `ValidationProblemDetails`, and the operation can answer through the problem writer, warning `SW2037` names the operation, and the client has as optional, for every use of the type in that client: the members the subclass and its bases declare beyond the framework's problem types, those of every variant of a polymorphic subclass, and, for a validation problem, `errors` (the flag of #343). The arm keeps its type, and the problem writer's answer is told from a JSON body of the status by its content type.

- **Can answer through the problem writer:** `ProblemHttpResult` as the return type or a member of `Results<…>` at any depth, also in a `Task` or a `ValueTask`; it says nothing of the problem, so every arm with such a type counts, also a member of `Results<…>` that writes the subclass as it is (`Conflict<FlavorProblem>` next to `ProblemHttpResult`). Or a call `TypedResults.Problem(problem)` or `Results.Problem(problem)` in the action's own return statements, as `AnsweredStatuses` reads them (#298, #334, #351): the arms whose type is the problem's static type, a base of it or derived from it (a `ProblemDetails` may be any subclass). No new reading of method bodies, so a call in a helper is not seen: there the members stay required although they do not arrive.
- **Not the arms of the framework:** the arm of model validation (status 400 of an operation that validates, ADR 0035), which MVC writes with its `errors`, also where an annotation declares it; and the arm of the typed `ValidationProblem` that #343 already made optional (`SW2029`, said once).
- **The status is not matched.** The overload that takes the object answers with its `Status` (500 without one), which the call does not show: the object is mostly built elsewhere (a variable, a factory method), and a constant in an object initializer would be the only case to read. Every arm of a related type counts, whatever its status. The other overloads (`TypedResults.Problem(detail, …, statusCode, …)`) and `Problem(…)` of `ControllerBase` build a plain `ProblemDetails`, which has no members of a subclass to lose, and do not count.
- **Modelled as it is: absent, never null.** `MayBeOmittedByServer`, not nullable: `flavor?: string`, and `heat?: number | null` where the member is nullable anyway. `IsRequired` and `IsExplicitlyRequired` stay, so a request shape keeps what the server demands (ADR 0033): TypeScript sends `FlavorProblemInput` with `flavor: string` where the type is also a request body; that type is there without this rule as well, since `heat` is optional in a request and not in a response.
- **.NET: nullable, value types too.** The .NET client has no absent value (ADR 0033, section 4). Where an ignore condition leaves a key out, the missing key stands for the default, which is what the record then holds; here it stands for nothing. So the IR says it: `FieldShape.MayBeDroppedByServer`, set next to `MayBeOmittedByServer` on the members this rule makes optional, and the .NET adapter types such a member nullable, `string? Flavor`, and `int? Scoville` for a value type, so a dropped member is told from a `0`. A new flag rather than another rule of the adapter on the framework's types (as `errors` has): which subclasses lose their members is known only from the operations. The record is one for both directions, so its parameter is nullable where the type is sent as well. A `null` there is not sent: such a parameter has `[JsonIgnore(Condition = WhenWritingNull)]` wherever it is, not only in the run of parameters with a default at the end (#223), so the server applies its default to a member it does not demand (`int Scoville` before `required string Flavor` would otherwise be sent as `null`, which the server refuses), and refuses a request without a member it demands, as it refuses one with `null`. The flag is false everywhere else, so the extracted model of every other backend has one more `false` per field and generates byte-identical output.
- **Which members:** those the subclass and its bases declare beyond the framework's problem types, as far as the server writes them; the framework's members are the catalog's. A member an ignore condition already leaves out is optional already and keeps its type (a value type left out at its default stays one in .NET); a member the serializer never writes (`[JsonIgnore]`) is none; a wire name of its own (`[JsonPropertyName]`) is kept. A subclass of `HttpValidationProblemDetails` loses its `errors` too: the flag of #343 makes them optional, and the arm's reference is one whose answer may lack them. `[JsonExtensionData]` stays where the framework's `ProblemDetails` has it.
- **A polymorphic subclass** is written as a plain problem whichever variant the object is, so the members of every type its union lists are optional. The union stays as it is: the model has no way to say that a value of it may arrive without a discriminator, and a variant of the base without one would be a second registration of the base in the .NET client's `[JsonDerivedType]`, which the serializer refuses. A TypeScript client that narrows on the discriminator finds no branch for such an answer; the .NET client's serializer reads a value without a discriminator as the base. `SW2037` says so for such an arm.
- **For the whole client,** since the type is one: also an operation that writes the problem as it is, a type derived from it that is used elsewhere only (its inherited members), and a hub method that returns it. The hubs' surfaces are compared before (ADR 0036): what the problem writer drops is no difference of the JSON options.
- **Telling the bodies of an arm apart (ADR 0038) by where the answer comes from,** as for `errors`: a dropped member counts as evidence where the answer is written with it (`TypedResults.Conflict(problem)` next to a `Lamp` of the status keeps its forms, told apart by `flavor`), and not in the arm of an operation that can answer through the problem writer (`TypeRegistry.ProblemMembersMissing`, by reference). There the content type is the evidence: the problem writer writes `application/problem+json` in every set-up, so the arm's reference is one the framework writes as problem JSON (`TypeRegistry.ProblemJson`), and a `Lamp` written as JSON next to it keeps both typed (`[ProducesResponseType<FlavorProblem>(409), ProducesResponseType<Lamp>(409)]` with `Results<Ok<Lantern>, ProblemHttpResult, Conflict<Lamp>>`). Only where the return type has `ProblemHttpResult` and no other result whose value is the type, a base of it or derived from it: `Conflict<FlavorProblem>` next to it writes the same type as JSON, a result of the backend's own may write anything, and an action returning `IResult` may write it as JSON in another return statement. There, and for two problems in one arm, which the content type does not separate, the arm is a union with `SW2004`, as for any two bodies without evidence.
- **The order of the calls is not read** (read since #368 where both calls are literal in one method, addendum below), as for `SW2029`: where `AddProblemDetails()` comes first the members arrive, they are optional all the same, and `SW2037` says so; it can be accepted in a baseline. Its message names the types as the arms have them (`GenericProblem<Lamp>`), says what arrives with `[ApiController]` and without it, that a polymorphic problem arrives without its discriminator in either order, and the ways out that need no generator: return the problem with a result that writes it as it is, or, under `[ApiController]` only, where an answer has a body, put the values into `Extensions`.
- **Each target's client by its own operations,** as for #343.

Consequences:

- **Breaking** for a backend with `AddProblemDetails()` and such an operation: the members of the subclass and `errors` need a check (`body.flavor ?? …`, `problem.Flavor ?? …`), in .NET a value type becomes nullable. Where the type is also a request body or a hub argument, TypeScript has a request shape of its own for it (`FlavorProblemInput`) where it had none, and the signatures that send it take that type (`taste(body: FlavorProblemInput)`, the mutations of `queries.ts`): a value of the response shape no longer fits (`TS2379` under `exactOptionalPropertyTypes`). A new `SW2037` can fail a run with `--warnings-as-errors` or a baseline. An arm of such an operation with the subclass next to another body of the status is told apart by the content type where the return type allows it, and a union with `SW2004` where it had forms otherwise.
- **IR:** `FieldShape.MayBeDroppedByServer` (this addendum is its ADR); the model snapshots of the sample backends have it as `false` on every field.
- Every other backend generates byte-identical output; the sample backends and the documentation's backends do not call `AddProblemDetails()`.
- **Tested:** `ProblemSubclassMembersTests` (the premise, in the .NET adapter's tests, and the extractor's rule, in the Roslyn tests: the ways through the problem writer, the ways that write it as it is, a subclass of a subclass, a subclass of the validation problem, the framework's validation problems and the arms that do not count, a polymorphic subclass, a generic one, wire names and ignore conditions, a request body, a hub, the forms of an arm by members and by content type, a target's filter), `ProblemSubclassMembersRoundTripTests` for the .NET and the TypeScript client against a hosted backend in both orders of the calls and without the call (the content type, a polymorphic problem, a request with members left out), with code of a caller's own under the repository's strict TypeScript options.

## Addendum (2026-12-08): a declared `ProblemDetails` no longer stands for the validation problem (#358)

Section 4 kept an arm of the action whose body is `ProblemDetails`, `HttpValidationProblemDetails` or `ValidationProblemDetails` as declared, since it describes the framework's response as well. For a validation problem that holds. For a plain `ProblemDetails` that somebody declared with its type (`BadRequest<ProblemDetails>`, `[ProducesResponseType<ProblemDetails>(400)]`, a convention or a result type that names it, a global declaration) it does not: the action or the middleware writes a plain problem, and model validation writes a `ValidationProblemDetails` next to it, whose `errors` the client read as an extension member.

**Decision:** the derived arm joins such an arm. Section 4 now keeps as declared an arm whose bodies are all of the `ProblemDetails` family when one of them is a validation problem, or when every one is a `ProblemDetails` nobody typed: an annotation or a global filter without a type, `DefaultApiConventions`, MVC's empty client errors (ADR 0019). Otherwise the arm has the declared `ProblemDetails` and `ValidationProblemDetails`, the pair of ADR 0038, addendum of 2026-12-08, with `SW2038` instead of `SW2004`.

The addenda for `errors` (#343, #345, #351) and for the problem writer (#352) apply first and unchanged: where they make the arm one validation problem, there is no pair.

## Addendum (2026-12-09): a validation problem of the action's own at model validation's status (#367)

The addendum for #352 left the arm of model validation out: MVC writes that `ValidationProblemDetails` with its `errors`. An action that may answer a validation problem of its own through the problem writer with the same status shares that arm, and its answer loses `errors` the same way. `[ProducesResponseType<HttpValidationProblemDetails>(400, "application/problem+json")]` on `Results<Created<Crate>, ProblemHttpResult> Upload(IFormFile file)`, which answers `TypedResults.Problem(new HttpValidationProblemDetails(errors) { Status = 400 })` for an empty file, had `errors` required; with `AddProblemDetails()` after `AddControllers()` the answer arrives as `type`, `title`, `status`, `traceId`, without `errors`, while model validation's 400 of the same action (a form without its file) has them (`ValidationProblemWriterRoundTripTests`, and the premise `ProblemSubclassMembersTests`: the framework's validation problem through the problem writer loses `errors` whatever its status). Nothing warned.

**Decision:** the framework's validation problem of the arm of model validation's status counts for the rule of #352 where the action may answer one of its own there: an annotation on the action or its controller, or its return type, declares `HttpValidationProblemDetails` or `ValidationProblemDetails` for 400, and the return type has `ProblemHttpResult` or a return statement hands the problem writer a related problem; or a return statement hands the problem writer a validation problem, the framework's or one derived from it (`HttpValidationProblemDetails` is the static type or a base of it). Then `errors` is optional (the flag of #343) and `SW2037` names the operation; the arm stays as it is.

- **The arm that only model validation answers stays:** without such a declaration and such a call, `ProblemHttpResult` in the return type says nothing about a validation problem, and a problem of a base type (`Results.Problem(new ProblemDetails { Status = 400 })`) does not make model validation's arm the action's. Nor does an API convention, whose 400 the framework's validation problem stands for because model validation answers it (section 4). A subclass of `HttpValidationProblemDetails` of the backend's own counted at every status already.
- **A helper that returns `ProblemHttpResult`** counts through the return type, where the annotation declares the validation problem; the helper's body is not read (#352), so without the annotation the arm stays model validation's.
- **The pair of #358** is not touched: a declared plain `ProblemDetails` next to model validation's problem is no declaration of a validation problem, and stays the pair. Where the rule applies to such an arm, its `errors` are optional; the pair is told apart by the declared member, not by `errors`.
- **#343, #345, #351:** the arm of the typed `ValidationProblem` is #343's and said once by `SW2029`, as before; the rules of #345 and #351 set the same flag without a warning and are not changed.

Consequences:

- **Breaking** for a backend with `AddProblemDetails()` and such an action: `errors` of both validation problems needs a check, in every client of the backend (the type is one), and a new `SW2037` can fail a run with `--warnings-as-errors` or a baseline.
- Every other backend generates byte-identical output; the sample backends and the documentation's backends do not call `AddProblemDetails()`.
- **Tested:** the extractor's rule in `ProblemSubclassMembersTests` (Roslyn: the declared problem, a helper, the return statements, and the arms that stay), `ValidationProblemWriterRoundTripTests` for the .NET and the TypeScript client against a hosted backend, with and without `AddProblemDetails()`.

## Addendum (2026-12-09): the order of `AddProblemDetails()` and `AddControllers()` (#368)

The addenda for #343 and #352 do not read the order of the calls: where `AddProblemDetails()` comes before `AddControllers()`, the members of a subclass and `errors` arrive, but the client had them optional and `SW2037` or `SW2029` named the operation. Such a backend could only accept the warnings in a baseline, and its client checked members that always arrive.

Measured with ASP.NET Core 10 (`ProblemDetailsOrderTests`, a hosted backend whose `Startup.Configure` makes every call itself, without an `Accept` header and with `Accept: */*`, which give the same answers):

| Set-up | Subclass (`flavor`), validation problem at 422 and at 400 through the problem writer, typed `ValidationProblem` | Polymorphic problem (`HotProblem` of `PolyProblem`) | Without `[ApiController]` | Model validation's 400 |
|---|---|---|---|---|
| `AddControllers(); AddProblemDetails();`, `AddControllers().Services.AddProblemDetails();`, `AddProblemDetails()` twice after it, and each of `AddControllersWithViews()`, `AddMvc()`, `AddMvcCore()`, `AddRazorPages()` first | `type`, `title`, `status`, `traceId`: no `flavor`, no `errors` | no `$type`, no `taste`, no `glow` | no body | `errors` |
| `AddProblemDetails(); AddControllers();`, `AddProblemDetails().AddControllers();`, a second `AddProblemDetails()` after, `CustomizeProblemDetails` (adds its extension to every problem but model validation's), and `AddProblemDetails()` before each sibling | `flavor`, `errors` | `taste`, `glow`, no `$type` | the problem with `flavor` | `errors` |
| an `IProblemDetailsWriter` of the backend's own registered before both | its own shape, `application/json` | the same | the same | `errors` |
| the same registered after both, or between `AddProblemDetails()` and `AddControllers()` | as the order of the two calls | | | |

Each call registers its writer once (`TryAddEnumerable`), the first registered writes: in a `ServiceCollection`, `AddProblemDetails()` before each of the five MVC calls gives `DefaultProblemDetailsWriter, DefaultApiProblemDetailsWriter`, after it the reverse. The members arrive as well after what a Program.cs typically registers first (`AddCors`, `AddAuthentication().AddCookie()`, `AddAuthorization`, `AddHttpContextAccessor`, `AddSignalR`, `Configure<T>`, `AddScoped<IFoo, Foo>()`, then `AddProblemDetails(); AddControllers();`). Of the shared framework's public extension methods on `IServiceCollection` (`Microsoft.NETCore.App` and `Microsoft.AspNetCore.App`), only `AddProblemDetails()` and those five register a problem writer: 243 were called (the defaults of optional parameters, a no-op delegate, a string, an empty configuration, a default value or null for a required one), 95 of them generic, constructed with a class of the test where the constraints allow it; 5 generic ones were not called, their constraints asking for an interface of the framework (`AddExceptionHandler<T>`, `AddHttpLoggingInterceptor<T>`, `AddHostedService<T>`, `AddOptionsWithValidateOnStart<T, TValidator>`). `WebApplication.CreateBuilder()`, `CreateSlimBuilder()` and `CreateEmptyBuilder()` register none.

The first reading of this addendum read "before" in any method body on any collection, with nothing before `AddProblemDetails()` that reaches the assembly of `IProblemDetailsWriter`. A review reproduced, against real hosts, five backends it read as "before" whose members do not arrive: a descriptor of a writer from a class library added with `builder.Services.Add(…)`; an assembly scan of a package (Scrutor's `Scan`) before the calls; `Startup.Configure(builder.Services)` with the calls in order, after a package method that registers MVC; `#if DEBUG` around one order and `#else` around the other; a local collection assigned again between the calls. A wrong "before" breaks the client, so the rule became a whitelist.

**Decision:** the order is read where nothing leaves it in doubt (`ProblemWriterOrderDetector`):

1. every call of `AddProblemDetails()` and of `AddControllers()`, `AddControllersWithViews()`, `AddMvc()`, `AddMvcCore()` or `AddRazorPages()` in the source is the framework's method and a statement of one method body (a block or an expression body), or of the top-level statements, itself or in a chain of calls: not in a branch, a loop, a lambda, a local function, a conditional access, or another method;
2. all of them are made on one service collection: the same parameter or local, or `Services` of the same one, also through extension calls that return the collection or MVC's builder, and `Services` of that builder;
3. the source does not name `IProblemDetailsWriter` or `IProblemDetailsService` (narrowed by the addendum of 2026-12-10, #382, to a registration or an implementation of one), and no `#if`, `#elif`, `#else` or `#endif` is among the calls;
4. the first call that registers MVC ends before the first `AddProblemDetails()`: "MVC first". A wrong "MVC first" only keeps what the client had before #368;
5. otherwise "service first" only where, in addition:
   - the collection is `Services` of a `WebApplicationBuilder` that a local of the same body gets, in a statement of that body, from `WebApplication.CreateBuilder(…)`, `CreateSlimBuilder(…)` or `CreateEmptyBuilder(…)`, and the local is never assigned again or passed by reference; a collection that comes in as a parameter can have MVC registered before the method runs. Other hosts (`Host.CreateApplicationBuilder`, `WebHost`, the generic host's `ConfigureServices`) are not read: their collection comes to the code from outside or was not measured;
   - no `#if`, `#elif`, `#else` or `#endif` is between that statement and the last of the calls;
   - every statement from that one to the first `AddProblemDetails()` (and its receiver in a chain) is understood: every method it calls, constructor it calls and property, field or event it reads belongs to an assembly of the shared framework, which is one read from a file in a folder named `Microsoft.NETCore.App`, `Microsoft.AspNetCore.App`, `Microsoft.NETCore.App.Ref` or `Microsoft.AspNetCore.App.Ref` (the runtime's `shared/…`, the SDK's `packs/…`, or the targeting pack in a NuGet cache; reference assemblies included); and none of them is a call that registers a writer, or a primitive that registers an arbitrary service: `Add` and `Insert` of the collection (`ICollection<ServiceDescriptor>`), any method of `ServiceCollectionDescriptorExtensions` (`Add`, `TryAdd…`, `Replace`, `RemoveAll`, …), the overloads of `AddSingleton`, `AddScoped`, `AddTransient` (keyed ones included) and `AddHostedService` that take a `Type`, and their generic forms where the service type is `IProblemDetailsWriter`, `IProblemDetailsService` or a type parameter. A delegate, a local function, `dynamic` and code that does not compile are not understood. In a lambda (options, a factory), creating an object and reading a member of any assembly is understood, a call must still be. So a method of the backend's own or of any package before `AddProblemDetails()` (`AddDbContext()` of Entity Framework Core, `AddOpenApi()` of `Microsoft.AspNetCore.OpenApi`, `Scan()` of Scrutor) leaves the order unread.

Anything else is "unread", and is treated as "MVC first": the client keeps the members and `errors` optional, as before. Helpers are not followed. The messages of `SW2037` and `SW2029` name what kept the order from being read: the call (`builder.Services.AddKioskStore(…) before AddProblemDetails() is code of the backend's own or of a package, not of the shared framework`), "the service collection comes from outside this method (a parameter)", "a preprocessor directive (#if, #elif, #else, #endif) is among the calls", "AddProblemDetails() and AddControllers() are not all called in one method", and so on.

- **"Service first":** the members and `errors` stay as declared, `SW2037` and `SW2029` are not reported, and the typed `ValidationProblem` no longer covers the pages' problem next to an empty `BadRequest` (#345's use of #343's flag): the arm is the pair of ADR 0038 with `SW2038`, as without `AddProblemDetails()`. The problem is written with the JSON options of HTTP (`ConfigureHttpJsonOptions`), not MVC's (`AddJsonOptions`); where the two differ, `SW1002` warns for the operation already.
- **A polymorphic problem (#363)** arrives without its discriminator in either order: under "service first" it stays as under "MVC first", members of every variant optional and `SW2037`, whose message says that only the discriminator is missing there. Not solved here, not made worse.
- **"MVC first"** keeps everything as it was; the messages say "calls `AddProblemDetails()` after `AddControllers()`" and where the other order would be read.
- **"Unread"** keeps everything as it was; the messages say where the order is read, why it is not here, and that where `AddProblemDetails()` comes first the warning stays and belongs in a baseline. So does a helper that writes the values into the `Extensions` of a plain `ProblemDetails` where an arm still declares the subclass: the declared type is what is read.
- **The way out the messages suggest** fits the status of the arm: `TypedResults.BadRequest(problem)` and `BadRequest(problem)` for a 400 (a validation problem at model validation's status, #367), `Conflict` for a 409, `NotFound`, `UnprocessableEntity`; `TypedResults.Json(problem, statusCode: …)` or `StatusCode(…, problem)` for another status or several.
- **#345, #351** set `errors` optional for an empty 400 and for MVC's `BadRequest()`, which arrive without them in either order; they are not changed. **#358** is not touched.
- A request whose `Accept` header the service's own writer declines (`text/plain`) is written by MVC's writer in either order; neither client sends one.

Consequences:

- **Breaking** for a backend whose order is read as "service first": the members of the subclasses and `errors` are required again (non-nullable in .NET), and `SW2037` and `SW2029` disappear; a baseline entry for them becomes stale. Code that checks them keeps compiling in TypeScript; in .NET a check of a non-nullable reference member gets a nullable warning, and of a value type (`int? Scoville` becomes `int`) does not compile where it uses `?? `, `.Value` or `.HasValue`.
- Every other backend generates byte-identical output; the sample backends and the documentation's backends do not call `AddProblemDetails()`.
- **Tested:** `ProblemDetailsOrderTests` (the premise, in the .NET adapter's tests: both orders, the siblings and a typical Program.cs against a hosted backend, the writers' registrations, the builders, the scan of the shared framework), `ProblemWriterOrderTests` (Roslyn: what is read and what is not, the five backends of the review among them, each with its reason), the extractor's rule in `ProblemSubclassMembersTests` and `ValidationProblemErrorsTests`, and `ProblemWriterOrderRoundTripTests` for the .NET and the TypeScript client against a backend that creates its builder and makes the calls in either order, also after a typical Program.cs.

## Addendum (2026-12-10): using the problem details service is no obstacle (#382)

Condition 3 of the addendum for #368 left the order unread wherever the source named `IProblemDetailsWriter` or `IProblemDetailsService`, also where it only used the service: a middleware that writes its refusals through `IProblemDetailsService`, as an exception handler or a CSRF check does, turned a Program.cs with `AddProblemDetails()` before `AddControllers()` into "unread", with `SW2037` and the members optional. The reference said "of its own", this ADR "does not name": the two disagreed.

Measured with ASP.NET Core 10 (a hosted backend with `AddProblemDetails(); AddControllers();`, a controller action that hands a subclass to the problem writer; `ProblemWriterOrderRoundTripTests` for the first two lines):

| Set-up | The subclass's member |
|---|---|
| the calls alone; with a middleware in the pipeline that takes `IProblemDetailsService` in `InvokeAsync` and writes through it | arrives |
| an `IProblemDetailsWriter` of the backend's own added with `AddSingleton` or `TryAddEnumerable(ServiceDescriptor.Singleton<…>())` before the calls, or with `Insert(0, …)` after them; `IProblemDetailsService` replaced (`Replace(…)`) | not: the backend's writer or service writes `{ "writer": … }` |
| the writer added with `AddSingleton` after the calls | arrives: it is never asked |

The service asks the registered writers in their order; resolving it registers nothing.

**Decision:** condition 3 reads "the source registers and implements no `IProblemDetailsWriter` and no `IProblemDetailsService`" (`ProblemWriterOrderDetector.WhatChangesTheWriter`), anywhere in the source, before or after the calls:

- **an implementation:** a type declared in the source whose interfaces, by symbol, include either one: directly, through an interface of its own, or through a base class of a package;
- **a registration:** either interface, by its written name or an alias of it, in `typeof(…)` or as a type argument of a call or of an object that is created; and, by symbol, a call whose inferred type arguments include either one where the method takes the service collection first or is a factory of `ServiceDescriptor` (`AddSingleton(sp => (IProblemDetailsWriter)…)`). That covers `Add…`, `TryAdd…`, `TryAddEnumerable`, `Replace`, `RemoveAll`, `ServiceDescriptor.Singleton…` and `Describe`, `new ServiceDescriptor(typeof(…), …)`, and a method of the backend or of a package that takes the type (Scrutor's `Decorate<T>`), without a list of names.
- **not a registration:** the type of a parameter, a field, a property, a local, a return value, a cast or a pattern (`IEnumerable<IProblemDetailsWriter>` included), `nameof`, a call that resolves a service (`IServiceProvider`, `ServiceProviderServiceExtensions`, `ServiceProviderKeyedServiceExtensions`, `IKeyedServiceProvider`, `ISupportRequiredService`, `ActivatorUtilities`), and a method or an object of the base library (`System…`: `OfType<T>`, `new List<T>()`), which registers nothing.
- **a reordering:** a call that can put a descriptor before the framework's writers, in place of one, or take one away, whose service type the source does not show: `Insert`, the indexer, `Remove`, `RemoveAt` and `Clear` of the service collection, and `Replace` and `RemoveAll` of `ServiceCollectionDescriptorExtensions`, not generic, with a descriptor or a `Type` that is no `ServiceDescriptor.…<T>()`, `ServiceDescriptor.…(typeof(T), …)`, `new ServiceDescriptor(typeof(T), …)` or `typeof(T)` where it stands (`builder.Services.Insert(0, Library.WriterDescriptor())`, measured: the library's writer writes). A plain `Add(descriptor)` after `AddProblemDetails()` appends, and a writer appended there is never asked (measured); before it, it is a registration primitive the walk does not understand.

A `typeof(…)` that is no argument of a resolution counts wherever it stands (a filter `services.Where(d => d.ServiceType == typeof(IProblemDetailsWriter))` before a `Remove`, an attribute): where it is unsure, the order stays unread, which only keeps the members optional. The reason names the registration (`builder.Services.AddSingleton<IProblemDetailsWriter, KioskWriter>() names IProblemDetailsWriter where it can register a service`), the type (`the source declares KioskWriter, which implements IProblemDetailsWriter`) or the reordering (`builder.Services.Insert(0, Library.WriterDescriptor()) changes the service collection with a descriptor whose service type the source does not show, …`). Either interface as a type argument of a method that is no registration primitive (a generic helper of the source that resolves a service, `Get<IProblemDetailsService>(context)`) keeps the order unread as well, since a call cannot be told from a registration by its name; its reason says that, not that it registers.

Consequences:

- **Breaking** for a backend whose order is now read as "service first": the members of its subclasses and `errors` are required again, `SW2037` and `SW2029` disappear for those operations, a baseline entry for them becomes stale; as in the addendum for #368.
- A writer registered through a method of a package or of a referenced project (`services.AddPackageProblems()`) after `AddProblemDetails()` is not seen, as before: a package or a referenced project that inserts its writer at the front is outside what the source shows (measured: its writer writes).
- **Tested:** `ProblemWriterOrderTests` (each form of registration, implementation and reordering, and the uses that are fine) and `ProblemWriterOrderRoundTripTests` at a real host, of the .NET client (the middleware; a writer registered with `AddSingleton` or `TryAddEnumerable` before the calls, inserted with `Insert(0, …)` after them, or a descriptor of it whose type the call does not show; the service replaced with `Replace`) and of the TypeScript client (the middleware, the registered writer).
