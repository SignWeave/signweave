# ADR 0032: Responses the backend declares once for the whole API

Date: 2026-11-24
Status: Accepted

Amends ADR 0018 and ADR 0019.

## Context

Many backends write their error responses outside the actions (#194). An exception-handling middleware turns exceptions into 400, 404, 409 or 500 with one error type, and an `IAuthorizationMiddlewareResultHandler` writes 403 with the same type. No action signature and no annotation shows this, so the generated client was wrong about every error:

- The 401 and 403 arms derived from authorization had no body (ADR 0018), so the JSON the server sends was dropped.
- The other statuses were not declared and arrived in the catch-all arm.

What worked was `[ProducesResponseType<ApiError>(400)]` and so on at a shared base controller: several annotations on a class for something that is not a property of the controllers, and no way to say "403 has this body" without also declaring 403 for anonymous operations. An assembly-level `[ProducesErrorResponseType]` only sets the body of error annotations that have none; it declares no status.

## Decision

### 1. The source of truth is ASP.NET's own mechanism: a response type among MVC's global filters

```csharp
builder.Services.AddControllers(options =>
{
    options.Filters.Add(new ProducesResponseTypeAttribute(typeof(ApiError), 400));
    options.Filters.Add(new ProducesResponseTypeAttribute<ApiError>(500));
});
```

`ProducesResponseTypeAttribute` is a filter, and a global filter applies to every action. A test asks a real ApiExplorer (`GlobalResponseFilterTests`): it reports the declared status and type for every action of the backend. So this is how ASP.NET Core itself, and with it an OpenAPI document, is told about a response of the whole API. SignWeave adds no attribute of its own.

**Detection** works like the detection of the JSON options (ADR 0009, ADR 0015), and follows an options lambda exactly as far (`ConfigurationLambda`, which both detectors use):

- **Where:** the options lambda of `AddControllers`, `AddControllersWithViews`, `AddMvc`, `AddMvcCore`, `AddMvcOptions`, and of `Configure<MvcOptions>` / `PostConfigure<MvcOptions>`.
- **What:** `Add(…)` or `Insert(index, …)` on MVC's filter collection with `new ProducesResponseTypeAttribute(…)` in every constructor form, with the `Type` and `StatusCode` properties set in an initializer, and the generic `ProducesResponseTypeAttribute<T>`. The status must be a constant and the type a `typeof`.
  - The collection is recognised by its type, so it is also read under another name (`var filters = options.Filters;`) and in a helper that takes it as a parameter.
  - **A subclass** of the attribute is read when its arguments visibly are the two things a response type consists of, one `typeof` and one constant status, and nothing else. What a subclass's constructor passes on is not read, so any other subclass (`new ServerErrorAttribute()`) is `SW2009`.
- **Error statuses only.** A global arm is an error arm: 400 to 599. A response type added for another status (`202`, `302`) is not applied and is reported with `SW2009`: it would give every operation a second success arm with a required body, and what an operation answers on success is its action's business.
- **How far:** the lambda's body, and one level into a method, local function or lambda-valued variable it calls.
- **A later declaration of a status replaces an earlier one.**
- **A response type that is found but cannot be read** (a status that is no constant, a filter built elsewhere and passed in a variable) is warning `SW2009` with the subject `responses.global`, and adds nothing. Other filters are ignored.
- **Limits, without a warning:**
  - a method group (`AddControllers(Configure)`), and a helper called from a helper, are not followed;
  - a condition around the call is not evaluated: a filter added inside `if (env.IsDevelopment())` is applied as if it were always added;
  - a filter added by a convention, an `IConfigureOptions<MvcOptions>` class or code in another assembly is not seen.

### 2. A config key declares the same thing and replaces detection

```yaml
responses:
  global:
    - type: MyApp.Errors.ApiError
      statuses: [400, 404, 409, 500]
```

- **Where the key lives:** a top-level `responses` block next to `serialization` and `routeOptions`, because it describes the backend and not one consumer. Its keys are checked like every other key (ADR 0022): an unknown one is `SW5001`.
- **`type`** is the full name of a type of the backend (or of a well-known type, `Microsoft.AspNetCore.Mvc.ProblemDetails`). A generic type cannot be named: its name names the definition, without type arguments, so it is refused with `SW5004`.
- **`statuses`** are error statuses. Another status has no effect and is warning `SW5002` with the subject `responses.global[0].statuses`.
- **When `responses.global` is present it replaces detection:** the filters in the source are not read. An empty list declares that there are no global arms.
- **Validation at load** (a `ConfigException`, like an unknown naming policy): an entry without a type or without a status, a status outside 100 to 599, a status declared twice.
- **A type name the backend does not have** is only known at extraction. It is warning `SW5004` with the key path as subject (`responses.global[0].type`) and a "did you mean"; the entry declares nothing.

### 3. Which operations get the arms

- **Every operation gets a global arm** for each declared status.
- **A global 401 or 403 never adds an arm.** It only gives its body to the derived arm (ADR 0018) that the operation has anyway. An anonymous operation gets no 401 or 403 arm: the middleware never answers it with one.
- **`[Authorize]` alone derives 401 only,** so a global 403 has no arm to type there.

### 4. Precedence: the action's own declaration wins

- **An arm the action declares itself for the same status wins:** through its return type, or through an annotation on the action or on the controller chain.
- **Nothing is merged,** so a global declaration never gives a status two bodies and never causes `SW2004`.
- **The one exception: an empty arm of the action for a status authorization derives too.** `Results<Ok<T>, UnauthorizedHttpResult>` under `[Authorize]` has a 401 of the action and a 401 of the middleware, which is one status on the wire. The middleware's carries the global body, and the action's arm declares no body that could be lost. So the status has the global body, and the action's own empty 401 is read as that arm without a body (every error body is read leniently, ADR 0027). Letting the empty arm win would hide the body of the response that is the common one.
  - An arm of the action **with** a body of its own keeps it (and is optional next to the derived arm, ADR 0017).
  - Where nothing is derived (an anonymous operation), the action's empty arm is all there is.

### 5. The body of a derived arm that a global declaration types

In the IR it is the declared body, not an optional one (`IsBodyOptional` is false): the declaration says that the status is written with this body.

**This has no visible effect on the generated types today.** Every error arm's body is typed optional and read leniently, whatever the IR says (ADR 0027): `{ status: 401; body?: ErrorInfo }`, `Unauthorized(ErrorInfo? Value)`. That stays so for a global arm, for the reason ADR 0027 gives and one more: the same status reaches the client from places the declaring middleware never sees. A proxy answers it, an action answers it itself without a body (section 4), or a middleware registered before the one that writes the body does. The flag records the intent, for an emitter that one day distinguishes it.

### 5a. A global 400 claims every 400 of an operation

A global arm types its status for the whole operation, whoever writes the response. That matters for 400 under `[ApiController]`: the automatic validation response is a `ValidationProblemDetails`, written by MVC before the action runs, and no action declares it. With a global 400 the client reads that response as the global type, so its members are missing (the body is JSON, so it is not dropped, it is mistyped).

This is not solved here (#214). Until it is, a backend that keeps the automatic validation response has two ways to stay truthful:

- give the validation response the global type, with `ApiBehaviorOptions.InvalidModelStateResponseFactory`;
- or leave 400 out of the global declaration.

### 6. Types and targets

- **The type is extracted like any response type:** it is a seed of the type graph, so it has a definition although no action names it, and include/exclude rules apply to it.
- **No IR change.** A global arm is an ordinary `RestResponse`, so all four targets emit it without knowing where it comes from.
- **A declaration without a type** behaves like an annotation without one (ADR 0019): the status takes the default error body (`[ProducesErrorResponseType]`, else `ProblemDetails` under `[ApiController]`).

## What the real framework showed, and where SignWeave differs

`GlobalResponseFilterTests` records what ApiExplorer of ASP.NET Core 10 reports for a backend with global response type filters. The premise holds: every action is reported with them. Three details differ from what SignWeave generates, on purpose:

| | ApiExplorer | SignWeave |
|---|---|---|
| An annotation on the action for the same status | the action's wins | the same |
| A status of the return type (`Results<Ok<T>, BadRequest<OwnError>>`) | the global filter replaces it: 400 is reported with the global type | the return type wins |
| 401 and 403 on an anonymous action | reported | no arm |
| The success response of `ActionResult<T>` | no longer reported at all | the 200 arm stays |

- **Return type against global filter.** The decision in section 4 was taken on the premise that a more specific declaration wins in ApiExplorer. That holds for annotations, not for the return type: to ApiExplorer the global filter is an annotation, and an annotation replaces the return type's arm (the rule of ADR 0019). SignWeave keeps the intent of the decision. The return type is what the compiler holds the action to, and a global declaration says what happens when no action is involved; letting it overwrite `BadRequest<OwnError>` would make the client wrong about a response the source states exactly.
- **401 and 403.** The framework does not connect a response type with authorization. SignWeave knows which operations the middleware can answer (ADR 0018).
- **The lost 200.** `ActionResult<T>` is reported with its 200 only while the action has no response annotation at all. A global filter is one, so an OpenAPI document of such a backend loses the success response of these actions unless each declares it. SignWeave reads the return type whatever else is declared (ADR 0019), so its clients are not affected. A backend that also publishes OpenAPI should know.

## Consequences

- **One declaration types the errors of the whole API,** in the place ASP.NET Core provides for it, and an OpenAPI document sees the same declaration.
- **With a global arm every operation returns a status-discriminated result, never a bare value.** An operation that returned `Promise<Order>` / `Task<Order>` and threw on an error status now returns a result with a 200 arm and the global arms. This is breaking for a backend that already has such a filter: its operations change shape with the upgrade. A global 401 or 403 alone does not have this effect.
- **A type named `ApiError` cannot be a body in a TypeScript target** without `[ClientRename]`: the name is the generated runtime's own (#54). The .NET target has no such limit.
- **Detection has the limits of the JSON options detection** (section 1). `responses.global` is the way out, and `SW2009` reports what was seen but not understood.
- **A global 400 mistypes the automatic validation response** of `[ApiController]` until #214 (section 5a).
- **Tested against a hosted backend:** `ErrorBodiesRoundTripTests` (.NET and TypeScript) call the generated clients against a backend with an exception middleware and an authorization result handler that write the global type.
- **The drift risk of annotations applies** (ADR 0019): a declaration can name a body the middleware does not write.
- **SignalR hubs are not covered.**
