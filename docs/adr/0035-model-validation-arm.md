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
