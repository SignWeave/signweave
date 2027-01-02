# ADR 0032: Responses the backend declares once for the whole API

Date: 2026-11-24
Status: Accepted

Amends ADR 0018 and ADR 0019.

## Context

Many backends write their error responses outside the actions (#194). An exception-handling middleware turns exceptions into 400, 404, 409 or 500 with one error type, and an `IAuthorizationMiddlewareResultHandler` writes 403 with the same type. No action signature and no annotation shows this, so the generated client was wrong about every error:

- The 401 and 403 arms derived from authorization had no body (ADR 0018), so the JSON the server sends was dropped.
- The other statuses were not declared and arrived in the catch-all arm.

What worked was `[ProducesResponseType<ApiError>(400)]` and so on at a shared base controller: several annotations on a class for something that is not a property of the controllers, and no way to say "403 has this body" without also declaring 403 for anonymous operations. An assembly-level `[ProducesErrorResponseType]` only sets the body of error annotations that have none; it declares no status.

Two more settings in `Program.cs` change what every action answers without a controller's source showing it (#53). ADR 0018 left both out:

- **`AddProblemDetails()` with `UseStatusCodePages()`.** The middleware writes a `ProblemDetails` body into an error response that has none: an action's `NotFound()`, the 401 and 403 of the authorization middleware, a path no action has. Endpoint metadata still says "no body", and so did SignWeave's arms, which dropped a body that is there.
- **A fallback policy and `MapControllers().RequireAuthorization(…)`.** Both make operations require authorization without an attribute, so those operations had no derived arms.

All of it is one concern: what the backend answers app-wide, outside its actions. It gets one mechanism: detection in the source, a key in the `responses` block of `signweave.yaml` that replaces it, and a warning where detection finds a setting and cannot read it.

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

- **Every operation gets a global arm** for each declared status. *(An entry of the config can limit its arms to the operations that answer the status already: see the addendum of 2026-12-08 on the scope of a global entry, #358.)*
- **A global 401 or 403 never adds an arm.** It only gives its body to the derived arm (ADR 0018) that the operation has anyway. An anonymous operation gets no 401 or 403 arm: the middleware never answers it with one.
- **`[Authorize]` alone derives 401 only,** so a global 403 has no arm to type there.

### 4. Precedence: the action's own declaration wins

- **An arm the action declares itself for the same status wins:** through its return type, or through an annotation on the action or on the controller chain.
- **Nothing is merged,** so a global declaration never gives a status two bodies and never causes `SW2004`. (One exception since: a global 400 next to the validation arm, section 5a.)

*Superseded by the addendum of 2026-11-30 (#261): an arm the action declares itself is joined with the global arm of its status. The exception below stands.*
- **The one exception: an empty arm of the action for a status authorization derives too.** `Results<Ok<T>, UnauthorizedHttpResult>` under `[Authorize]` has a 401 of the action and a 401 of the middleware, which is one status on the wire. The middleware's carries the global body, and the action's arm declares no body that could be lost. So the status has the global body, and the action's own empty 401 is read as that arm without a body (every error body is read leniently, ADR 0027). Letting the empty arm win would hide the body of the response that is the common one.
  - An arm of the action **with** a body of its own keeps it (and is optional next to the derived arm, ADR 0017).
  - Where nothing is derived (an anonymous operation), the action's empty arm is all there is.

### 5. The body of a derived arm that a global declaration types

In the IR it is the declared body, not an optional one (`IsBodyOptional` is false): the declaration says that the status is written with this body.

**This has no visible effect on the generated types today.** Every error arm's body is typed optional and read leniently, whatever the IR says (ADR 0027): `{ status: 401; body?: ErrorInfo }`, `Unauthorized(ErrorInfo? Value)`. That stays so for a global arm, for the reason ADR 0027 gives and one more: the same status reaches the client from places the declaring middleware never sees. A proxy answers it, an action answers it itself without a body (section 4), or a middleware registered before the one that writes the body does. The flag records the intent, for an emitter that one day distinguishes it.

### 5a. A global 400 claims every 400 of an operation

A global arm types its status for the whole operation, whoever writes the response. That matters for 400 under `[ApiController]`: the automatic validation response is a `ValidationProblemDetails`, written by MVC before the action runs, and no action declares it. With a global 400 the client reads that response as the global type, so its members are missing (the body is JSON, so it is not dropped, it is mistyped).

This was not solved here (#214). Until it was, a backend that kept the automatic validation response had two ways to stay truthful: give the validation response the global type, with `ApiBehaviorOptions.InvalidModelStateResponseFactory`, or leave 400 out of the global declaration.

**Amendment (#214, ADR 0035): a global 400 is merged with the validation arm.** The automatic validation response is now a derived arm of its own, for the operations whose request is validated. Where a global arm declares 400 as well, the status has two bodies that both occur: the global type, from whatever the declaration stands for, and `ValidationProblemDetails`, from MVC. The arm's body is the union of the two.

- **This is the one place where a global arm is merged** instead of winning or stepping back (section 4). Neither rule fits: letting the global arm win is the mistyping described above, and letting the derived arm win would drop the declared body.
- **`SW2004` is not reported for the merge.** Nobody declared two bodies by mistake; the combination is made by SignWeave, on purpose.
- **TypeScript** types it `body?: ErrorInfo | ValidationProblemDetails`; **.NET** has `JsonElement?` there, as for every status with different bodies (ADR 0017).
- **Not merged** for an operation that does not get the validation arm (ADR 0035 says which do), and not when the backend turns the validation response off or replaces it (`SuppressModelStateInvalidFilter`, `InvalidModelStateResponseFactory`, or `responses.invalidModelState: none`): then the global arm is the whole truth, and a factory that writes the global type is described exactly by it.
- **An arm the action declares itself for 400 still wins over the global one** (section 4). It is then combined with the validation arm in the same way, by ADR 0035. *(Since #261 it is joined with the global one, and the validation arm joins both: see the addendum of 2026-11-30. This section is then no longer the one place where a global arm is merged.)*

### 6. Types and targets

- **The type is extracted like any response type:** it is a seed of the type graph, so it has a definition although no action names it, and include/exclude rules apply to it.
- **No IR change.** A global arm is an ordinary `RestResponse`, so all four targets emit it without knowing where it comes from.
- **A declaration without a type** behaves like an annotation without one (ADR 0019): the status takes the default error body (`[ProducesErrorResponseType]`, else `ProblemDetails` under `[ApiController]`).

### 7. Status code pages with ProblemDetails (#53)

- **Detected:** a call of `AddProblemDetails()` and a call of `UseStatusCodePages()` without arguments, anywhere in the backend's source. One of them alone changes nothing (the tests show it: the pages alone write plain text, the service alone writes nothing).
- **Effect:** every error arm (4xx, 5xx) without a body gets an **optional** body of the well-known type `ProblemDetails` (ADR 0016). Handler arms and derived arms alike, also an arm derived from the settings of section 8.
- **Why optional:** whether the body is written depends on where the response comes from, which the source of an action does not show.
  - The middleware fills only what passes it. Registered behind the authorization middleware, it fills an action's empty 404 and never sees that middleware's 401. SignWeave does not read the order of the pipeline.
  - A response that already has a body is left alone, and a proxy can answer the same status (ADR 0027).
  - The request's `Accept` header did not matter in the tests: the body was written for `text/html` and `image/png` as well.
- **A global arm wins for its statuses:** an arm that comes from a global declaration (sections 1 to 5) stays as declared, also one declared without a body (`typeof(void)`). An arm of the action itself that is empty gets the optional body, whether or not a global declaration names the same status, because the action's own arm won over that declaration (section 4) and is empty on the wire. *(Since #261 an empty arm of the action for a status a global declaration names has the global body and the ProblemDetails of the pages, both optional. See the addendum of 2026-11-30.)* The exception of section 4 comes first: an empty 401 or 403 of the action next to a derived arm with a global body is that arm, with the global body, and gets no ProblemDetails.
- **No arm is added.** An operation without an error arm keeps returning its value: the pages fill an unrouted 404 too, but that is no response of the operation.
- **Status code pages that write something of their own** (`UseStatusCodePages` with a handler, an options object or a format, `UseStatusCodePagesWithReExecute`, `UseStatusCodePagesWithRedirects`) change nothing. Next to `AddProblemDetails()` they are warning `SW2009` with the subject `responses.emptyErrorBody`: there such pages may well write a ProblemDetails, and the key answers it. Without `AddProblemDetails()` nothing is reported: nothing suggests a ProblemDetails, and an arm without a body does not read what the pages write, so the warning would only ask for a key that changes nothing.
- **Config:** `responses.emptyErrorBody: problemDetails | none` replaces detection, and with it the warning.

### 8. Authorization without an attribute (#53)

- **A fallback policy** is detected where it is set: `FallbackPolicy = …` in the options lambda of `AddAuthorization`, `AddAuthorizationCore` or `Configure<AuthorizationOptions>` (followed like every options lambda), and `AddAuthorizationBuilder().SetFallbackPolicy(…)`.
  - It applies to the operations **without authorization metadata of their own**; `[AllowAnonymous]` still wins. An operation under `[Authorize]` is not affected: the framework does not evaluate the fallback policy for it.
- **`MapControllers().RequireAuthorization(…)`** (also `MapDefaultControllerRoute`, `MapControllerRoute`, `MapAreaControllerRoute`, in one chain or through a local variable) is metadata of **every** controller endpoint. It applies to every operation that is not anonymous, next to the operation's own attributes: with a policy, an operation under a plain `[Authorize]` gets a 403 arm as well. With such a convention no controller endpoint is without metadata, so a fallback policy no longer applies to one. *(Changed by #475, see the addendum of 2027-01-02: what the methods for conventional routes return applies to the actions without a route of their own, which are not part of a client.)*
  - **A route group hands the convention down.** `app.MapGroup("api").RequireAuthorization().MapControllers()` guards the controllers as the direct call does (a test asks a real pipeline). So what `MapControllers()` is called on is read too: every `RequireAuthorization(…)` in that chain, through local variables (`var api = app.MapGroup("").RequireAuthorization(); api.MapControllers();`) and called on such a variable as a statement of its own.
  - **A group that cannot be followed** (`MapControllers()` on a `RouteGroupBuilder` that is a parameter or a field) is `SW2009`: the group may require authorization where it was made. The application itself (`app.MapControllers()`, `endpoints.MapControllers()` in `UseEndpoints`) is no group and needs no following. *(Changed by #475, see the addendum of 2027-01-02: the startup code is followed through methods, parameters, fields and lambdas.)*
- **What a policy requires** is read where it is written:
  - "authenticated user only" gives 401: `new AuthorizationPolicyBuilder().RequireAuthenticatedUser().Build()` (also with `AddAuthenticationSchemes`, and with scheme names in the constructor, as literals or constants: `new AuthorizationPolicyBuilder(JwtBearerDefaults.AuthenticationScheme)`), a builder lambda that calls nothing else, `DefaultPolicy`, `RequireAuthorization()` without arguments, `new AuthorizeAttribute()`.
  - Anything more gives 401 and 403: another `Require…` call or `AddRequirements`, policy names (policies are not resolved, as in ADR 0018), an `AuthorizeAttribute` with a policy or roles.
  - `FallbackPolicy = null` requires nothing.
  - `DefaultPolicy` means the framework's default unless the source sets it; then what is set there is read the same way.
- **A policy built elsewhere** (a variable, a method call, a builder that starts from another policy), or set in several ways that disagree, is not followed. It is warning `SW2009` with the subject `responses.fallbackAuthorization` or `responses.controllerAuthorization`, and derives nothing: a guess could be wrong in either direction. *(Changed by #266, see the addendum of 2026-12-01 of [ADR 0018](0018-authorization-derived-response-arms.md): such a setting now counts as authorization of unknown content. The operations it applies to, unless `[AllowAnonymous]`, get a 401 and a 403 arm and are not anonymous. Only a route group that cannot be followed, without a `RequireAuthorization(…)` on a route group in sight, still derives nothing. Since #475 "in several ways that disagree" holds for the fallback policy only: what the route groups and the controllers' builder require adds up.)*
- **Config:** `responses.fallbackAuthorization` and `responses.controllerAuthorization`, each `none | authenticated | policy`, replace the detection of their setting, and with it the warning.
- **The derived arms are ordinary derived arms:** a global 401 or 403 types them (section 3), and status code pages give them the optional body (section 7).

## What the real framework showed, and where SignWeave differs

`GlobalResponseFilterTests` records what ApiExplorer of ASP.NET Core 10 reports for a backend with global response type filters. The premise holds: every action is reported with them. Three details differ from what SignWeave generates, on purpose:

| | ApiExplorer | SignWeave |
|---|---|---|
| An annotation on the action for the same status | the action's wins | the same; since #261 both, joined |
| A status of the return type (`Results<Ok<T>, BadRequest<OwnError>>`) | the global filter replaces it: 400 is reported with the global type | the return type wins; since #261 both, joined |
| 401 and 403 on an anonymous action | reported | no arm |
| The success response of `ActionResult<T>` | no longer reported at all | the 200 arm stays |

- **Return type against global filter.** The decision in section 4 was taken on the premise that a more specific declaration wins in ApiExplorer. That holds for annotations, not for the return type: to ApiExplorer the global filter is an annotation, and an annotation replaces the return type's arm (the rule of ADR 0019). SignWeave keeps the intent of the decision. The return type is what the compiler holds the action to, and a global declaration says what happens when no action is involved; letting it overwrite `BadRequest<OwnError>` would make the client wrong about a response the source states exactly.
- **401 and 403.** The framework does not connect a response type with authorization. SignWeave knows which operations the middleware can answer (ADR 0018).
- **The lost 200.** `ActionResult<T>` is reported with its 200 only while the action has no response annotation at all. A global filter is one, so an OpenAPI document of such a backend loses the success response of these actions unless each declares it. SignWeave reads the return type whatever else is declared (ADR 0019), so its clients are not affected. A backend that also publishes OpenAPI should know.

`AppWideResponsesTests` records what a real pipeline answers for the settings of sections 7 and 8. They hold as described there. Two things differ from how #53 was first put:

- **`RequireAuthorization` is not a second kind of fallback.** The issue and the first decision treated both settings as "operations without their own authorization metadata get the derived arms". That is the fallback policy. The convention is evaluated together with an action's own `[Authorize]`: under `RequireAuthorization("staff")`, an action with a plain `[Authorize]` answered 403 to an authenticated caller without the role. SignWeave implements what the framework does, hence two config keys instead of one.
- **"Optional because it depends on the request"** is right in its conclusion, not in its reason: the `Accept` header made no difference. What decides is where in the pipeline the response is produced and whether it already has a body.

## Consequences

- **One declaration types the errors of the whole API,** in the place ASP.NET Core provides for it, and an OpenAPI document sees the same declaration.
- **With a global arm every operation returns a status-discriminated result, never a bare value.** An operation that returned `Promise<Order>` / `Task<Order>` and threw on an error status now returns a result with a 200 arm and the global arms. This is breaking for a backend that already has such a filter: its operations change shape with the upgrade. A global 401 or 403 alone does not have this effect.
- **A type named `ApiError` cannot be a body in a TypeScript target** without `[ClientRename]`: the name is the generated runtime's own (#54). The .NET target has no such limit. *(Nor has the TypeScript family since #292: `rest-client.ts` no longer imports the runtime's `ApiError`, so the name is free, see [ADR 0040](0040-results-and-helpers-typescript.md).)*
- **Detection has the limits of the JSON options detection** (section 1). `responses.global` is the way out, and `SW2009` reports what was seen but not understood.
- **A global 400 mistyped the automatic validation response** of `[ApiController]` until #214; the two are merged since (section 5a, ADR 0035).
- **Tested against a hosted backend:** `ErrorBodiesRoundTripTests` (.NET and TypeScript) call the generated clients against a backend with an exception middleware and an authorization result handler that write the global type, and `AppWideResponsesRoundTripTests` against one with a fallback policy and status code pages that write ProblemDetails. The TypeScript client's requests are recorded in Node, sent to the hosted backend, and its answers are fed back to the client.
- **The drift risk of annotations applies** (ADR 0019): a declaration can name a body the middleware does not write.
- **An operation under a fallback policy or a convention changes from a bare value to a result,** like one under `[Authorize]` (ADR 0018). It is breaking for a backend that has such a setting.
- **Empty error arms gain an optional body** for a backend with `AddProblemDetails()` and `UseStatusCodePages()`: `{ status: 404 }` becomes `{ status: 404; body?: ProblemDetails }`, `NotFound` becomes `NotFound(ProblemDetails? Value)`. Code that built or matched the case without a value has to change.
- **Out of scope:** policies registered by name are not resolved; `MapControllers().AllowAnonymous()`, authorization on a route group that is made in another method, and custom `IAuthorizationPolicyProvider`s are not read *(a route group made in another method is read since #475, and `AllowAnonymous()` on it or on the controllers, see the addendum of 2027-01-02)*; `UseExceptionHandler()` with ProblemDetails declares no status and stays for a global declaration (section 1); the order of the middleware pipeline is not read.
- **SignalR hubs are not covered.** *(Since #46 a hub without authorization attributes takes the fallback policy for its connection, see the addendum of 2026-11-25 of [ADR 0018](0018-authorization-derived-response-arms.md); since #252 a registered service is no parameter of a hub method, see the addendum below. The response arms of this record are for REST only.)*

## Addendum (2026-11-25): the container's registrations are read the same way (#229)

Which parameter of an action is a service is another thing a backend says once, outside its actions: in its container. Since .NET 7 a registered service needs no `[FromServices]`. #231 took an interface or an abstract class for a service, since nothing can create one from a request; a concrete class (`AppDbContext db`, `OrderService orders`) was still taken for the body.

`RegisteredServiceBindingTests` asks a hosted backend, with ApiExplorer as the witness of what a request supplies:

| Registration | A parameter of that type without an attribute, under `[ApiController]` |
|---|---|
| `AddScoped<T>()`, `AddTransient`, `AddSingleton`, with a factory, with an instance, `typeof(T)`, `TryAdd…`, `Add(new ServiceDescriptor(typeof(T), …))` | injected; no parameter of the request |
| in an extension method of the backend's own that the startup code calls (`services.AddBackend()`) | injected |
| in a method nobody calls | the body: the registration is not in the container |
| `AddSingleton<Settings>()`, where `Settings` has settable members and a constructor without parameters | injected: the container is asked first, whatever the type looks like |
| `AddHttpContextAccessor()`, for `IHttpContextAccessor` | injected |
| none, for `IFormFile`, `IFormFileCollection`, `IFormCollection` | the request's form (ApiExplorer: `FormFile`) |
| none, for `IQueryCollection`, `IHeaderDictionary`, `IRequestCookieCollection` | the body, which nothing can read: MVC has no binder for them |
| `AddScoped(typeof(Repo<>))`, for `Repo<Item>` | injected |
| `AddHttpClient<T>()`, for `T` and for `HttpClient` | injected |
| `AddScoped<IStore, Store>()`, for `Store` | the body: the container resolves `IStore`, not `Store` |
| `AddHostedService<T>()`, for `T` | the body: registered as `IHostedService` |
| `AddKeyedSingleton<T>("k")`, for `T` | the body; injected with `[FromKeyedServices("k")]` |
| none | the body |
| any, with `[FromBody]` on the parameter | the body: the attribute decides |
| any, with `ApiBehaviorOptions.DisableImplicitFromServicesParameters = true` | the body |

On a controller without `[ApiController]` nothing is injected without an attribute: the binder creates an object of the type itself and fills it from the request (`Built built` gets `?Name=q`), and the action fails where it cannot create one.

1. **Detection:** `ServiceRegistrationDetector` reads the registration calls in the code that runs when the backend starts: the program (top-level statements or `Main`), the methods of a class named `…Startup`, and every method, local function and constructor of the source those call or name as a method group, across the projects the backend references, each with its own semantic model. A registration in an extension method of the backend's own is found through the call of that method.
   - **A registration in a method nobody calls does not count.** The first version of this change read every registration call of the source; an unused `AddUnused(this IServiceCollection s) => s.AddScoped<Dto>()` then took the body away from an action that reads `Dto` from it.
   - **A condition around a registration is not evaluated:** the registration counts. A call through an interface or through a delegate that comes from elsewhere is not followed.
   - **A project without a program and without a startup class** is a library whose registration methods another project calls: there every method counts.
   - A call counts by what it binds to (a method that adds to an `IServiceCollection`, or of `ServiceDescriptor`), and by its name where the semantic model cannot bind it. The service type is the first type argument, written or inferred, or the first `typeof`.
   - The Entity Framework Core methods are read by their names (`AddDbContext`, `AddDbContextPool`, `AddDbContextFactory`, `AddPooledDbContextFactory`), without a hosted proof: the package is no reference of the tests.
2. **A registered type is server-only where the framework injects it:** under `[ApiController]`, for a parameter that names no source and whose type MVC calls complex. It is in no client method, like every server-only parameter.
3. **Nothing is guessed.** What the source does not prove stays what it was, a parameter of the request, as the framework reads it when the type is not registered. Where the parameter may be meant as a service, the new warning `SW2052` says so and why: registered under another type, as a hosted service or under a key; registered, on a controller without `[ApiController]` or with the injection turned off; or not registered as far as the source says, and of a shape a request cannot fill (it derives from `DbContext`, or a parameter of its constructors is no property of it). "Looks like a service" is kept that narrow on purpose: a name (`…Service`) or a missing setter proves nothing.
4. **An injection that could be a mistake is said.** A parameter that is left out because its type is registered is reported with `SW2052` where all of this holds: the operation has no request body and no form; the type is a class of the backend's source with a constructor without parameters and a member a request can set, so a body could fill it; and it is no `DbContext`. That is the one place where a registration that does not hold at run time (one under a condition, one in a method that is reached and never executed) would take a body away without anyone being told.
   - **Not for every injected service.** A warning for every parameter that would otherwise have been the body was tried on a typical backend: a context, a repository and a service injected into `GET`, `DELETE` and `POST` actions without a body got one warning per action, for parameters nobody could mistake for a body. A service class has a constructor that takes its dependencies and no settable members, and none of these is reported; neither is a service next to a real body, where the framework would not start if the type were not registered. The sample backends inject nothing into their actions and get no warning either way.
5. **Registrations that are seen and cannot be read are reported once per run,** with `SW2052` and the subject `services`: a registration whose type is in a variable (`AddScoped(type)`, `new ServiceDescriptor(type, …)`), and assembly scanning (`Scan(…)`). What was read may then be incomplete; `[FromServices]` on a parameter is the fix. A registration made by a package's own method (`AddIdentity`, `AddMediatR`) is not reported: every backend has such calls, and what they register is seldom a parameter of an action.
6. **No config key.** The other settings of this record have one that replaces detection. Here the source has the override already, and it is exact per parameter: `[FromServices]` says "injected", an attribute that names a source says "from the request", and either ends the warning. A list of service types in `signweave.yaml` would say the first again, further away from the action. *(There was no such list before this change either; the explicit list is the framework's own types in `ServerOnlyFilter`, which is unchanged.)*
7. **`DisableImplicitFromServicesParameters` is read** wherever it is assigned: `true` turns the rule off, a value that is no constant is not known, and both keep the parameter with `SW2052`.
8. **Of the interfaces of `Microsoft.AspNetCore.Http` only the form types are request data** (`IFormFile`, `IFormFileCollection`, `IFormCollection`). #231 exempted the whole namespace from "an interface without a source is a service", so `IHttpContextAccessor` was taken for the body. It is a service now, like every other interface there.

- **Breaking for a client that had such a parameter:** the method loses it, and where the service was the operation's only "body" the operation changes its shape: it has no body, so under the default `responses.invalidModelState` it loses the 400 arm a body gives, and a method whose only other arm is the success returns its value where it returned a status-discriminated result. The service's type, and the types only it referenced, are no longer generated. On `GET` such an operation was left out of the TypeScript family (`SW2013`) and is back.
- **Not seen:** a package's own registration method, a third-party container, a registration in a referenced assembly without source. Hub methods, into which SignalR injects services as well, are not covered. *(They are since #252, see the next addendum.)*

## Addendum (2026-11-25): hub methods (#252)

SignalR takes a hub method's parameter from the container as well, and asks more simply than MVC: a parameter whose type is registered is injected, a class or not, with no `[ApiController]` in play. The generator removed only `[FromServices]` parameters, so `Task Run(string a, IClock clock)` became `run(a, clock: unknown)`, which the server answered with "Failed to invoke". `HubServiceParameterTests` asks a hosted hub:

| Parameter | What SignalR does |
|---|---|
| a registered interface or class, no attribute | injected; the caller passes the other arguments |
| `[FromServices]`, `[FromKeyedServices("k")]` | injected |
| an interface nothing registers | an argument: a JSON object fails the call, `null` reaches the method |
| `CancellationToken` | injected into a method that returns a stream (`SW3001` for the others) |
| a registered type, with `HubOptions.DisableImplicitFromServicesParameters = true` | an argument; `[FromServices]` still injects |
| `[FromKeyedServices]`, with that switch | `MapHub` throws: the application does not start |
| that switch with `AddHubOptions<THub>` (`HubOptions<THub>`) | for that hub only; it wins over `AddSignalR(o => …)` and `Configure<HubOptions>` for every hub, `false` as well as `true` |

1. **The rule of this addendum applies to hub methods,** with SignalR's question: a parameter whose type `ServiceRegistrationDetector` finds registered is no parameter of the client method, unless `HubOptions.DisableImplicitFromServicesParameters` is set for the hub. SignalR asks the container only (`IServiceProviderIsService`), so a type that is not found registered stays a parameter, an interface too, which a caller can pass `null` for (it keeps its `SW4002`); unlike an action, where nothing could bind such a type. A receiver interface's events are the client's handlers and keep every parameter.
2. **The switch is read per options class and per hub.** `ApiBehaviorOptions` and `HubOptions` have a property of one name; the assignment's symbol says which, so MVC's switch no longer turns the rule off for hubs, nor the hubs' for actions. An assignment to `HubOptions<THub>` (the options of `AddHubOptions<THub>`) is that hub's and wins over one to `HubOptions`.
3. **`SW2052` where the reading is in doubt,** with the hub method as its subject: a registered type under the switch (or a value of it that is no constant), a type registered only otherwise (as an implementation, a hosted service, under a key), a class that looks like a service without a registration, and an interface or an abstract class not found registered where the backend registers services in a way that is not read. The note about registrations that are not read (subject `services`) is reported for a backend with hubs only as well.

## Addendum (2026-11-30): an action's own arm joins the global arm of its status (#261)

Section 4 let an arm the action declares itself win over the global arm of the same status. Its premise was that the action's declaration is the more specific statement about that status. It is not: the two describe different writers. The action writes its body when it returns its result; the middleware the declaration stands for (an exception handler) writes the global body when the action throws, for the same operation and the same status. Letting the action's arm win dropped a body that arrives: the middleware's `ErrorInfo` reached a TypeScript caller typed as the action's `string` or problem, and next to an empty `NotFound` it was not read at all.

`ErrorBodiesRoundTripTests` (.NET and TypeScript) host a backend with such a middleware and call the generated clients against it, for each kind of own arm below.

1. **The global arm joins the action's own arm of the same status:**

   | The action's own arm | The arm | `SW2004` |
   |---|---|---|
   | the global body's type | that type | no |
   | without a body | the global body, optional: the action answers without one | no |
   | another type (`BadRequest<OwnError>`, `BadRequest<ProblemDetails>`, `[ProducesResponseType<string>(400)]`) | both: TypeScript has the union, .NET `JsonElement?` (ADR 0017) | yes |

   - **`SW2004` reports the difference,** as for any status that somebody declared with two bodies: the warning is about an arm whose type is an approximation, and that is what the union is, whoever caused it. Its message names the action's bodies and the global ones. *(Since [ADR 0038](0038-response-body-forms.md) (#269) a client tells the forms of such an arm apart where it can, with a `kind` in TypeScript and one member per form in .NET, and `SW2004` is raised only where it cannot; the validation body is a form like the others.)*
   - **The validation arm still joins without a warning** (section 5a, ADR 0035). A 400 can now have three bodies, the action's, the global one and `ValidationProblemDetails`; only the first two are reported, since only they are somebody's declaration.
   - **A declaration without a body** (`typeof(void)`) adds nothing to an own arm.
2. **The exception of section 4 stands:** an empty 401 or 403 of the action next to the derived arm is that arm, with the declared body. A global 401 or 403 still never adds an arm (section 3): an anonymous operation's own 401 stays as declared. An own 401 or 403 with a body is joined with the derived arm's global body.
3. **A text among the bodies is read as text.** A union that contains `string` is read by the response's content type, as a single `string` is (#232): JSON is parsed, so a JSON string arrives without its quotes, and any other content type is the text as it is. Before, the union was read as JSON only, and a `text/plain` body was dropped. The test pins what MVC writes: `BadRequest("…")` behind `ActionResult<T>` is `text/plain` for a request without `Accept` (`HttpClient`) or with `*/*` (`fetch`), and a JSON string for `Accept: application/json`; `TypedResults.BadRequest("…")` is a JSON string whatever the request accepts. In .NET the text is a `JsonElement` of kind `String`, so the arm keeps the one type a union has there.
4. **Status code pages (section 7):** an empty own arm for a status a global declaration names gets both: the `ProblemDetails` the pages write into the action's empty response, and the global body the middleware writes; both optional. An own arm the framework fills itself (MVC's `NotFound()` under `[ApiController]`, an annotation without a type) has its `ProblemDetails` already, and joins the global body the same way. A status that only a global declaration names stays as declared, as before.

Consequences:

- **Breaking:** arm types widen. `BadRequest(OwnError? Value)` becomes `BadRequest(JsonElement? Value)` where the global type differs, and `{ status: 400; body?: OwnError }` becomes `body?: OwnError | ErrorInfo`; an empty own arm gains the global body. The new `SW2004` warnings can fail a run with `--warnings-as-errors` or a baseline; accept them per operation (`SW2004 Orders.Get`) or declare one type for both.
- **No IR change.** A joined arm is an ordinary `RestResponse` with several bodies.
- **A backend without a global declaration** generates byte-identical output, except for an arm whose own merged bodies include a `string` (`Results<BadRequest<string>, BadRequest<Problem>>`), which now reads a text body as text as well.

## Addendum (2026-12-06): an empty answer of the action next to a body of the same status (#334)

Section 7 gives every error arm without a body the optional `ProblemDetails` of status code pages, and the addendum of 2026-11-30 an empty arm of the action that is joined with a global body. One case fell between them: an action that answers a status both empty and with a body that something else types.

```csharp
[HttpPost("{id:int}/unlock")]
[ProducesResponseType<DenialProblem>(401)]
public Results<Ok<Lantern>, UnauthorizedHttpResult, JsonHttpResult<DenialProblem>> Unlock(int id) => …;
```

The action's empty arm and the annotated one were merged by status first (ADR 0017), and status code pages were applied to the merged arm, which had a body. That the action's own arm was empty was lost, so the arm was `DenialProblem` alone, optional.

`EmptyErrorArmRoundTripTests` asks a hosted backend (.NET 10), for 401 and 404:

| Set-up | The empty answer | The typed answer |
|---|---|---|
| `AddProblemDetails()` and `UseStatusCodePages()` | `application/problem+json`, a `ProblemDetails` (`type`, `title`, `status`, `traceId`) | as written: `application/json`, or the content type the action names |
| `UseStatusCodePages()` alone | `text/plain`, `Status Code: 401; Unauthorized` | the same |
| `AddProblemDetails()` alone | no body, no content type | the same |
| neither | no body, no content type | the same |

The clients before this change, with both calls: TypeScript handed out the filled answer as a `DenialProblem` whose required `flavor` was `undefined`; .NET deserialized it into `Unauthorized(DenialProblem? Value)` without an error, with `Flavor` null although its type is not nullable. Nothing threw and nothing warned.

**Decision:** where status code pages write ProblemDetails (the condition of section 7: both calls, or `responses.emptyErrorBody: problemDetails`) and the action answers an error status empty next to a body of its own for that status, the arm has both: the pages' `ProblemDetails` and that body.

- **A body of its own** is one the action declares for the status: its return type, an annotation on the action or its controller chain, an API convention, a result type of the backend's own (`IEndpointMetadataProvider`). The same rule as for a global body (addendum of 2026-11-30, point 4), so an annotation of the action and a global declaration of the same type give the same arm.
- **Both answers may be members of the return type** (`Results<Ok<Lantern>, NotFound, NotFound<DenialProblem>>`, `Results<Ok<Lantern>, BadRequest, ValidationProblem>`). The return type's arms are merged by status before anything else, so the extractor reads the members a second time for the error statuses that have an empty member next to one with a body; no IR change. `BadRequest` next to `ValidationProblem` gives the pages' problem next to `HttpValidationProblemDetails`, both problem JSON: a union with `SW2004`, where the pages are declared by `responses.emptyErrorBody: problemDetails` without `AddProblemDetails()`. With `AddProblemDetails()` the validation problem arrives without its `errors` too, which are then optional, so the arm is `HttpValidationProblemDetails` alone, without `SW2004` (ADR 0035, addendum of 2026-12-06 on the typed validation problem, #343).
- **A body of the any-type** (`[ProducesResponseType<object>(404)]` next to `NotFound`) gets nothing: `unknown` and `object?` read the pages' problem as it arrives, so adding it would only warn.
- **The exception of section 4 stands:** an empty 401 or 403 of the action that is the derived arm with a global body gets no ProblemDetails.
- **The 400 of model validation is no body of the action.** An empty `BadRequest` next to it alone stays as it was (`ValidationProblemDetails`, optional). Next to a body of the action as well, the arm has all three, which nothing tells apart (`SW2004`): both problems are problem JSON.
- **The rules for several bodies apply unchanged** (ADR 0038). A body of the backend's own written as `application/json` is told apart from the pages' problem by its content type: `kind: "ProblemDetails"` or `"DenialProblem"`, `Unauthorized(ProblemDetails? ProblemDetails, DenialProblem? DenialProblem)`. A body derived from `ProblemDetails` is not: the arm is a union, `JsonElement?` in .NET, with `SW2004`.
- **A body the source declares as `application/problem+json`** is written with the content type of the pages' problem, so that content type is no evidence there (ADR 0038, evidence 4, whose premise is that only the framework's problems carry it). The arm is a union with `SW2004`. Without this, the issue's own action would have sorted its `DenialProblem` into the `ProblemDetails` form, where the .NET client read it correctly before. Read is what the source shows without analysing what the action's code computes: any content type of an annotation, a convention, a result type's metadata or a global filter (the additional ones included); a `[Produces]` of the action or its controller that names it (for every error status); and a constant content type in the action's own return statements, as `SW2024` reads them (`TypedResults.Json`, `Results.Json`, the `ContentTypes` initializer of an MVC `ObjectResult`; for every error status where the status is no constant).
- **A body written as problem JSON where the source does not show it** (a helper, a filter, a middleware, a content type that is no constant, `ContentTypes` assigned a collection instead of initialised) keeps the content-type evidence and arrives as the `ProblemDetails` form, without a warning, as documented under evidence 4 in `docs/reference/responses.md`. Decided so: the common case, a body written as `application/json`, keeps its typed forms, and a body of another type written as problem JSON is rare. Rejected: dropping the content-type evidence on this path (every such arm would be one union with `SW2004`, and `JsonElement` in .NET), and a test of the body's required members before the content type (a new rule for ADR 0038, and a `ProblemDetails` with an extension of that name would be taken for the body). The second can still be added later without changing a type.
- **Without the two calls nothing changes:** the arm is the typed body, optional, as before, since the empty answer has no body or one that is no JSON.

Consequences:

- **Breaking** for a backend with status code pages and such an action: the arm is split by `kind` (one member per form in .NET) or becomes a union with `SW2004`. Every other backend generates byte-identical output; the sample backends and the documentation's backends have no such action.
- **No IR change.** The arm is an ordinary `RestResponse` with several bodies.
- **Not covered:** an annotated body next to the middleware's own empty 401 or 403 under `[Authorize]`, without an empty answer of the action. Section 7 fills that answer too where the pages run before the authorization middleware, so the same mistyping is possible there; whether the middleware or an authorization result handler writes the annotated body cannot be told from the source. *(Covered since #344: see the next addendum.)*

## Addendum (2026-12-06): the middleware's empty 401 or 403 next to a body of the action (#344)

The addendum above left out the derived arm: an operation under `[Authorize]`, or under authorization without an attribute (section 8, a global `AuthorizeFilter`), whose action declares a body for 401 or 403 without answering that status empty itself.

```csharp
[Authorize]
[HttpGet("vault")]
[ProducesResponseType<DenialProblem>(401)]
public Results<Ok<Lantern>, JsonHttpResult<DenialProblem>> Vault() => …;
```

The derived arm has no body, the action's arm has the `DenialProblem`; merged by status (ADR 0017, ADR 0018 decision 3) the arm was `DenialProblem`, optional, and status code pages were applied to the merged arm, which had a body. `AuthorizeEmptyArmRoundTripTests` asks a hosted backend (.NET 10) whose authentication handler answers its challenge and its forbid empty, as JWT bearer does, with the action writing its `DenialProblem` as `application/json` once the caller passes:

| Set-up | The middleware's 401 | The middleware's 403 (a policy the caller fails) | The action's 401 and 403 |
|---|---|---|---|
| `AddProblemDetails()`, `UseStatusCodePages()` before `UseAuthentication()`/`UseAuthorization()` | `application/problem+json`, a `ProblemDetails` | the same | as written: `application/json` |
| the same, the pages after `UseAuthorization()` | no body, no content type | the same | the same |
| `UseStatusCodePages()` alone, before | `text/plain`, `Status Code: 401; Unauthorized` | `Status Code: 403; Forbidden` | the same |
| `AddProblemDetails()` alone | no body, no content type | the same | the same |
| neither | no body, no content type | the same | the same |

A cookie scheme, under `[ApiController]`, answers the challenge 401 and the forbid 403 with a `Location` (#335): with the pages before authorization both arrive as `application/problem+json` with the `Location`, after it empty. A redirect of that status is filled like any other empty answer, so it needs no rule of its own.

The clients before this change, with both calls and the pages before authorization: TypeScript typed the filled answer as a `DenialProblem` (`ApiResponseOptionalBody<401, DenialProblem>`, `flavor` undefined); .NET deserialized it into `Unauthorized(DenialProblem? Value)` without an error, `Flavor` null.

**Decision:** the addendum above applies to the derived arm. Where status code pages write ProblemDetails (the condition of section 7) and authorization derives a 401 or 403 for an operation whose action declares a body for that status, the arm has both: the pages' `ProblemDetails` and that body.

- **A body of the action** is one it declares in the ways of the addendum above: its return type (a result type of the backend's own in `Results<…>`), an annotation on the action or its controller chain, an API convention. The rules of ADR 0038 and the problem-JSON rule of the addendum above apply unchanged: a body written as `application/json` is told apart by the content type (`kind`, one member per form in .NET); one derived from `ProblemDetails`, or one the source declares or writes as `application/problem+json`, is a union with `SW2004` (`JsonElement?` in .NET); what the source does not show keeps the content-type evidence. A body of the any-type gets nothing.
- **A derived arm whose status a global declaration names stays as declared** (sections 4, 5 and 7, unchanged), with a body or without one (`typeof(void)`): the declaration says what the middleware's answer has, also with an empty 401 of the action next to it. Measured is only the plain handler, which writes nothing; a declaration whose body the middleware does not write (no challenge or forbid event that writes it) is mistyped there as before, and is not detected.
- **The order of the pipeline is not read,** as for every arm of section 7: registered after the authorization middleware, the pages leave its answer empty, and the `ProblemDetails` form never arrives; the arm is wider than needed, not wrong.
- **What does not change:** an operation under `[Authorize]` without a body of its own for the status keeps the derived arm (`ProblemDetails`, optional); `[AllowAnonymous]` derives nothing, so its annotated body stays alone; an empty 401 of the action next to its body is the case of the addendum above already; the operation's `Authorization`, and with it `anonymous` and `onUnauthorized` in TypeScript, are untouched.
- **Without the two calls nothing changes:** the arm is the typed body, optional, as before.

Consequences:

- **Breaking** for a backend with status code pages and such an operation: the arm is split by `kind` (one member per form in .NET) or becomes a union with `SW2004`. Every other backend generates byte-identical output; the sample backends and the documentation's backends have no such operation.
- **No IR change.** The arm is an ordinary `RestResponse` with several bodies.

## Addendum (2026-12-08): a global `ProblemDetails` next to the validation arm (#358)

Section 5a merges a global 400 with the validation arm, and ADR 0035 (section 4) kept an arm whose body is of the `ProblemDetails` family as declared. The two met in a backend that declares the framework's `ProblemDetails` for 400 for the whole API, because a middleware answers some requests with one: the global arm came first, ADR 0035 found a `ProblemDetails` and kept it, and model validation's `ValidationProblemDetails` was never generated. The client read its `errors` as an extension member, and nothing said so. Where an annotation of the validation problem stood next to the global `ProblemDetails` (an upload with `[ProducesResponseType<HttpValidationProblemDetails>(400, "application/problem+json")]`), the two were joined (addendum of 2026-11-30) and reported as `SW2004`, which no change of the backend's types could end.

**Decision:** a `ProblemDetails` that is declared as such for 400 (by section 1 or 2, an annotation, a convention or a result type that names it) no longer stands for model validation's answer. The arm has both, the plain problem and the validation problem: the pair of ADR 0038, addendum of 2026-12-08, which a client cannot tell apart by the evidence of ADR 0038, and which it reads untold unless `responses.problemDiscriminator` declares a member that tells them apart.

- **What still stands for both** is a `ProblemDetails` nobody typed: `[ProducesResponseType(400)]` and a global filter without a type, `DefaultApiConventions`, MVC's `BadRequestResult`. That is the framework's own reading of such a declaration (ADR 0019), and ApiExplorer lists it so. *(Note: `DefaultApiConventions` is no such case where model validation applies to the action and no `[ProducesErrorResponseType]` names another error type: since #307 its 400 is the `ValidationProblemDetails` itself, see [ADR 0019](0019-response-annotations.md), addendum of 2026-12-04 for #307, detail (c).)*
- **A validation problem the action declares** (`ValidationProblem`, `[ProducesResponseType<ValidationProblemDetails>(400)]`) still stays as declared: it is the framework's answer.
- **`SW2004` is not reported for the pair alone.** One warning per target, `SW2038`, says how many operations have it, under the key that ends it. The upload above loses its `SW2004` and counts toward `SW2038`.
- **No IR change.** The arm has two bodies, as every merged arm; with the key it has forms (ADR 0038).

**Consequences:** breaking for a backend with a global `ProblemDetails` for 400 (or a global filter with that type) and operations with the validation arm: the arm is a union in TypeScript and `ProblemDetails` in .NET, where it was `ProblemDetails` alone, with `SW2038`. Backends without such a declaration generate byte-identical output.

## Addendum (2026-12-08): the scope of a global entry (#358)

The addendum above makes a declared `ProblemDetails` for 400 and model validation's 400 one arm with both problems. It left the second half of #358 open: a middleware that answers some failures as a 400 `ProblemDetails` without `errors` can only be declared with `responses.global`, and section 3 then gives every operation the arm, also a `GET` and a `DELETE` without input that never had a 400. Users want to say that the body can come where the status is answered already, without a 400 on every operation.

**Decision:** an entry of `responses.global` takes an optional key `scope`.

```yaml
responses:
  global:
    - type: Microsoft.AspNetCore.Mvc.ProblemDetails
      statuses: [400]
      scope: answered      # all (the default) | answered
```

- **`all`** (the default, and the key absent): section 3 as before. Configs without the key generate byte-identical output.
- **`answered`**: the entry applies to an operation, status by status, only where the operation answers that status without any entry of `responses.global`: an arm from the return type (a status without a body included, `BadRequest` in `Results<…>`), an annotation on the action or its controller, an API convention, a result type of the backend's own, the arms authorization derives (ADR 0018), the arm of model validation (ADR 0035); or a status a return statement of the action visibly writes.
- **A status written in the action's code counts where SignWeave reads it.** It gives no arm of its own (ADR 0019), but an entry without the key gave such an operation its arm, and the 400 that does happen arrived typed; a scope that dropped it would lose exactly those answers when moving to the key, without a warning. Read are the action's own return statements (also in an `if`, a conditional, a `switch` expression, an `async` action; `AnsweredStatuses.ErrorStatusesWritten`): the calls of `ControllerBase` and the MVC result classes whose class fixes the status (`BadRequest()`, `NotFound(value)`, `new ConflictResult()`, …), `StatusCode(n)` and `Problem(statusCode: n)` with a constant status, `new StatusCodeResult(n)`, and the calls of `TypedResults` and `Results` of a fixed error status (`BadRequest`, `ValidationProblem`, `Unauthorized`, `NotFound`, `Conflict`, `UnprocessableEntity`, `InternalServerError`, `StatusCode(n)`, `Problem(statusCode: n)`). Not read: a status that is no constant, `Problem()` without a status, `ValidationProblem()` of `ControllerBase`, `Forbid()` and `Challenge()`, a helper method, a local function, a lambda, a variable, a filter, a middleware. Such a status is declared with an annotation; the responses reference says so.
- **Judged before any global entry is applied,** on the operation's own arms, the derived ones, whether it gets model validation's arm and what its return statements write: the order of the entries changes nothing, and two entries with the key do not open a status for each other. A status is declared once in `responses.global` (section 2), so the decision is one per status.
- **Where the entry applies, the operation is what the entry without the key gives;** where it does not, what it is without the entry. The applied entries go through `GlobalArms.Apply` unchanged, so the joins of the addendum of 2026-11-30, status code pages (section 7, the addenda of 2026-12-06) and the pair of the addendum above, untold with `SW2038` or told apart by `responses.problemDiscriminator`, are the same rules. The entry's type is kept for the target only where the entry reached an operation (#176): elsewhere it is not generated unless something else uses it.
- **The middleware can still answer any operation.** Its answer to an operation without the arm is a status the operation does not declare and arrives in the catch-all arm, with its status, its text and its JSON: nothing is lost, it is untyped. That is the trade the key makes, stated in the responses reference: use it where such an answer is a rare failure.
- **Reached is what `GlobalArms.Apply` applies.** A global 401 or 403 types only the arm authorization derives (section 3): an anonymous action's own `UnauthorizedHttpResult` answers 401 and still takes no global body, as without the key. Such a status does not count as reached, so the warning below says that the entry changes nothing, and its type is not kept.
- **An entry that reaches no operation of a target for a status** has no effect there. As for the neighbouring keys that are declared and change nothing (a `renames` entry that is not applied, an `operations` entry an attribute overrules), that is warning `SW5002`, once per entry, naming the statuses, with the entry as subject (`responses.global[i]`); not a new code, since nothing needs to tell it from them. It is per target: an operation the target leaves out does not count, and targets with the same result share the line.
- **Only for the config.** A response type among MVC's global filters (section 1) has no such setting, and SignWeave adds no attribute of its own: a backend that wants the scope declares its arms in `responses.global`, which replaces the detection.
- **Validated at load:** a value other than `all` or `answered` (in any case; a number, a signed number or a list of names such as `answered, all` is no value), a list or a mapping is a `ConfigException` that names `responses.global[i].scope`. The other values of `responses` (`emptyErrorBody`, `invalidModelState`, `fallbackAuthorization`, `controllerAuthorization`) are compared by name the same way; before, `Enum.TryParse` took `-1`, `+1` or `none, problemDetails` without a word.
- **The name:** `scope`, with `answered` as in the responses reference's own wording ("the operations that answer 400"). A key for the optionality of `errors` alone (the other option of #358) was not taken: it would describe one type for one status, where the entry describes any body, and the problem pair of the addendum above already gives the plain problem its own form.

Consequences:

- **Not breaking:** a new optional key; without it every config generates the same output with the same warnings.
- **No IR change.** The arms are ordinary `RestResponse`s, decided in the extractor.

## Addendum (2027-01-02): a route group is followed through the backend's code (#475)

Section 8 reads what `MapControllers()` is called on "in that chain" and "through local variables". A method of the backend in that chain was taken for a convention of the framework: `app.Api().MapControllers()` with `Api(this IEndpointRouteBuilder e) => e.MapGroup("/api").RequireAuthorization()` had no 401 arm, its operations were anonymous, and nothing said so. Only a parameter or a field of the type `RouteGroupBuilder` was reported.

**Decision:** the startup code is walked as it runs (`StartupWalk`), from the program on, statement by statement and into every method of the backend and of the projects it references, with what each call passes for the parameters. `MapGroup(…)` makes a builder, `RequireAuthorization(…)` is noted on the builder its receiver stands for, and `MapControllers()` is noted with what it is called on. What applies to the controllers is then what their builder and the groups around it carry.

The first version of this change went the other way, from `MapControllers()` back to where its group comes from. Each form of helper needed a rule of its own (an extension method, a helper that returns the group it mapped on, a variable that is assigned again, several `return`s), every missing rule was a silent gap or a false 401, and two assignments in a circle did not end. Walking forward needs none of these rules: a helper does what it does.

- **What an expression may be counts.** Of a condition that is not known both branches are walked, of several `return`s each counts, and several `MapControllers()` add up. A 401 arm that one configuration never answers is harmless; one that is missing is not.
- **Only what is certain decides a condition.** `app.Api(secured: false)` does not take the branch of `if (secured)`. A value the walk does not know (a setting, the environment, an `out` argument) is kept as unknown next to those it knows, so `var on = false; if (production) on = configuration.GetValue<bool>("Auth");` decides nothing. A property or a field decides only where nothing outside its class can write it later.
- **The conventions of the groups and of the builder add up.** `RequireAuthorization()` on the group and `RequireAuthorization("staff")` on the controllers is a policy, and no longer `SW2009`.
- **`AllowAnonymous()`** on the controllers or on a group takes away every `RequireAuthorization(…)` around it, as in the routing. It counts only where it always runs, on that one builder: not in one branch of a condition, after an early `return`, in a `try` that is caught, or on what may be one of two groups. It takes away the conventions alone: a fallback policy still gives its arms, and an action's own `[Authorize]` keeps them, both of which the routing would drop.
- **Members hold everything the walked code writes into them,** whatever the instance: two objects of one class share their fields, so a group that one of them secures counts for the other as well. A virtual member or one of an interface is that of the object where its `new` is seen, else every implementation in the source counts.
- **Lists, arrays and dictionaries** stand for all that is put into them, also by a method they are given to, as do a `Task` and a `Lazy`. The parts of a tuple and of an anonymous object are told apart.
- **A lambda is given builders only.** A builder that is passed to a method with a lambda may be what the lambda is called with, in a parameter of a builder type. The handlers of the minimal APIs of a group are so not walked with it: that was slow, and could find a 401 where there is none.
- **A conventional route is not the controllers.** `MapDefaultControllerRoute()`, `MapControllerRoute(…)` and `MapAreaControllerRoute(…)` map the controllers with an attribute route as well, but what they return stands for the actions without one: `app.MapDefaultControllerRoute().RequireAuthorization()` leaves the others open, as a hosted backend shows. The group such a route is mapped on applies to both.
- **Of a startup class** the constructor, then the `Configure…Services` and then the `Configure…` methods run, also those it inherits. It is one by its name (`…Startup`, or `Startup` with an environment, such as `StartupProduction`) or because `UseStartup` names it, in the backend or in a project it references. Its other methods count where they are called, and so does a `Configure…` method that the class itself or its base class calls. A static class is one only in a library without a program and without another startup class: nothing but a test calls its methods by name.
- **Code that is not seen to run counts for nothing,** with one exception: where the walk reaches no `MapControllers()` at all, something maps them that it does not see (reflection, a class the service container makes), and then each one in the source counts.
- **Only code that has to do with the endpoints is entered.** A search by name from `MapGroup`, `MapControllers`, `RequireAuthorization`, `AllowAnonymous` and the builder types finds the methods that matter before the walk. The rest of the backend, such as the services behind the endpoints, is not walked.
- **Limits:** a loop is walked at most twice, a method with the same arguments is entered at most twice inside itself, calls nest 60 deep, and a walk has 10,000 calls, and 100 more for each method it enters: a backend with a class for each endpoint has many methods, and 1,000 such classes with a few helpers each were over the fixed number. A walk that meets one of the last two is not complete: while a `RequireAuthorization(…)` on a group, on the controllers or on a convention builder is seen, that is `SW2009` with a reason of its own, and authorization of unknown content.
- **What is not followed** is `SW2009`, with the same assumptions as before: a group from an indexer of the backend, a LINQ query expression, reflection, the service container or a package. Where the type is `IEndpointRouteBuilder` it does not say that it is a group, so it counts only while a `RequireAuthorization(…)` on a route group is seen. The same holds the other way round: a `RequireAuthorization(…)` on a group or a controllers' builder that is not followed puts that of the controllers in doubt. Next to authorization that is read, neither adds a warning: the operations have their 401 arm.
- **Known and accepted:** a lambda that runs later (`new Lazy<RouteGroupBuilder>(() => root.MapGroup(""))`, a deferred `Select`) sees its variables as they are where it is written. Where `root` is replaced by a secured group between the two, the 401 arm is missing. Authorization that is added as metadata, `WithMetadata(new AuthorizeAttribute())`, is not read (#483).

`ControllerGroupTests` asks a hosted backend for the main shapes: the client has the 401 arm exactly where the server answers 401. `AppWideResponseTests` has the others.

**Not breaking by the letter,** but a client of such a backend changes: its operations get the 401 arm (and a 403 arm for a policy) and are no longer anonymous, so the TypeScript adapter calls `onUnauthorized` for them. A backend whose unused code secured the controllers loses the arm.

## Addendum (2027-01-02): authorization that a referenced project sets up (#486)

A fallback policy, a default policy and a global `AuthorizeFilter` were read in the backend's own project only. A shared `AddAppAuth(this IServiceCollection services)` with `SetFallbackPolicy(…)` gave no arm, its operations counted as anonymous, and nothing said so, while the same call in `Program.cs` was read.

**Decision:** they are read in the referenced projects as well, in the code the startup code reaches (`ServiceRegistrationDetector.ReachableCode`, the code whose service registrations count). A setup method there that nobody calls says nothing: a shared project has such methods for several services. In the backend's own project every call counts, as before, whether its code is seen to run or not. A call through an interface is not followed into a referenced project (#491).

A method group is followed like a lambda (`AddAuthorization(Apply)`), here and in the backend's own project, where it was not read either.

**Still read in the backend's own project only:** the response types among the global filters, `AddProblemDetails()`, status code pages, the JSON options and `ApiBehaviorOptions`. Their keys say what a referenced project sets.
