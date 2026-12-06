# ADR 0018: Derive 401/403 response arms from authorization metadata

Date: 2026-09-26
Status: Accepted

## Context

Authentication and authorization middleware answer 401 and 403 before a controller action runs. Those responses are not part of the handler's `Results<…>` union, so today the generated clients only see them in the catch-all arm. ASP.NET documents responses a handler doesn't produce itself through endpoint metadata, not through the return type. Swashbuckle, for example, adds 401 and 403 to every `[Authorize]` operation. Declaring `UnauthorizedHttpResult`/`ForbidHttpResult` in every union would be dead code in the handler. It would also drift from the attributes that actually enforce access.

`PolicyEvaluator.AuthorizeAsync` challenges (401) when authentication failed, and forbids (403) when an authenticated caller fails a requirement. A bare `[Authorize]`, or one that only sets `AuthenticationSchemes`, uses the default policy (`RequireAuthenticatedUser`). That policy can only produce 401.

## Decision

1. **Effective authorization per REST operation.** The extractor collects `[Authorize]` and every subclass of `AuthorizeAttribute` from three places: the action, the controller, and the controller's base classes. The attribute is `Inherited = true` and `AllowMultiple = true`. `[AllowAnonymous]` on the action, the controller or a base class overrides everything, matching the authorization middleware.

   **Attributes that are no `AuthorizeAttribute` (#119).** What the middleware evaluates is not the class but two interfaces, and both are collected:
   - `IAuthorizeData`, also on an attribute of the backend's own that does not derive from `AuthorizeAttribute`. Its `Policy` and `Roles` are what its code returns, so it counts as a requirement like a subclass does (decision 2): 401 and 403.
   - `IAuthorizationRequirementData` (ASP.NET Core 8): an attribute that carries its requirements itself, without a policy name. The middleware adds them to the endpoint's policy. `RequirementDataAuthorizationTests` asks a real pipeline: nobody is challenged (401), an authenticated caller that fails the requirement is forbidden (403), on the action and on the controller, and `[AllowAnonymous]` still wins. Such an attribute was not collected at all, so its operations had no derived arm.
2. **Derived arms:**
   - **401, no body:** added when the operation requires authentication.
   - **403, no body:** added when it also has an authorization requirement. A requirement means any of these: `Policy` is set; `Roles` is set; the attribute is a subclass of `AuthorizeAttribute`. Custom subclasses typically encode a policy in their constructor.
   - **Over-approximation is intended.** Policy definitions are not resolved, so a named policy that only requires an authenticated user still yields a 403 arm. An arm that never occurs is harmless; a missing one is the bug this ADR fixes.
3. **Merging:** derived arms merge with the handler arms by status under ADR 0017. A handler's `ForbidHttpResult` and a derived 403 become one arm. A handler 403 with a body plus a derived bodyless 403 become one arm with an optional body. *(With status code pages that write ProblemDetails, that arm has their `ProblemDetails` next to the body since #344: they fill the middleware's empty answer. See ADR 0032, addendum of 2026-12-06 on the middleware's empty 401 or 403.)*
4. **Single-response operations become unions.** Under ADR 0013, an operation with one response keeps a bare `T`/`void` return and throws on non-2xx. An authenticated operation now has at least two statuses, so it gets the discriminated result like any other multi-status operation. The same attribute therefore always produces the same contract, whatever the handler signature looks like.
5. **Out of scope:**
   - SignalR hubs: hub authorization acts on the connection or the invocation, not on per-operation statuses (#46). (Note: see the addendum below.)
   - Authentication requirements that attributes don't reveal, i.e. a global `FallbackPolicy` or `RequireAuthorization()` conventions (#53).
   - Surfacing *which* requirement guards an operation. (Note: the model has it since the addendum of #266; no client shows it.)
   - 429 from rate limiting.

A second kind of derived arm was added later: the 400 of `[ApiController]`'s automatic model validation (ADR 0035).

## Consequences

- **Typed 401/403:** authenticated endpoints expose them in every target.
- **Breaking change:** single-response `[Authorize]` operations change from a bare return type to a status union, and callers must handle the statuses. Samples that relied on exceptions for 401 must be migrated.
- **Global requirements are invisible:** apps that require authentication only through a fallback policy get no derived arms until #53.
- **Bodies are not modelled:** a 401/403 that carries a body anyway (e.g. `UseStatusCodePages` with `AddProblemDetails`) is described as bodyless; see #53. (ADR 0032 has since added that body: with status code pages that write ProblemDetails, an error arm without a body gets an optional `ProblemDetails` body.)

## Addendum (2026-11-25): authorization of hubs (#46)

`[Authorize]` and `[AllowAnonymous]` on a hub and its methods reached no generated client. `HubAuthorizationPremiseTests` connects to a hosted hub with a SignalR connection of its own, and `HubAuthorizationRoundTripTests` does the same with the generated TypeScript and .NET clients:

| The hub | The client observes |
|---|---|
| `[Authorize]` on the hub, no token | the negotiation is answered 401; no connection exists. TypeScript: `start()` rejects with `FailedToNegotiateWithServerError` ("… Status code '401'"), the same error type as for a network error. .NET: `HttpRequestException` with `StatusCode` 401; for a network error the status is null |
| `[Authorize(Roles = "admin")]` on the hub, a user without the role | 403 on the negotiation |
| a fallback policy that requires an authenticated user, a hub without attributes | 401 on the negotiation |
| `[Authorize(Roles = "admin")]` or `[Authorize(Policy = …)]` on a method, a user who fails it | the call fails with `HubException` / an `Error`: "Failed to invoke 'Admin' because user is unauthorized"; the connection stays open |
| `[Authorize]` on a method of a hub without one, no token | the connection is made; that call fails as above |
| `[AllowAnonymous]` on a method of an authorized hub | the method can be called, by a caller who can connect: an anonymous caller still gets 401 on the negotiation |

1. **The IR has the effective authorization of a hub and of each hub method** (`HubContract.Authorization`, `HubMethod.Authorization`, `HubAuthorization`; IR additions), collected as for an operation (decision 1): `IAuthorizeData` and `IAuthorizationRequirementData` on the hub class and its base classes, and on the method.
   - **Connecting** requires the class's attributes, else the fallback policy (ADR 0032); `[AllowAnonymous]` on the class wins over both.
   - **A call** requires the class's and the method's attributes; `[AllowAnonymous]` on the method skips the check. The fallback policy guards the endpoint, not a call.
   - The requirements are recorded in words, by what the attributes say: a role set, a policy name, an attribute of the backend's own. Policies are not resolved, as for the 403 arm.
2. **The generated hub clients say it in their doc comments**, in all four targets: on the hub client's interface (and `use<Hub>Hub`) what connecting requires and how a refusal shows; on a method what it requires beyond that, and that a refused call throws while the connection stays.
3. **No result type for an invocation.** A refused call throws, as every failed SignalR call does; that is how both clients of SignalR report it.
4. **A refused connection can be told from a network error.** .NET: by `HttpRequestException.StatusCode`, as SignalR's client throws it; nothing is added. TypeScript: SignalR keeps the status only in the error's message, so `hub-client.ts` exports `refusedStatus(error): 401 | 403 | undefined`, for a `start()` of one's own and for the `error` of the Vue composable and the React hook. It is emitted with every hub client, since not every requirement is seen (below).
5. **A token can be supplied wherever the wrapper builds the connection:** `accessTokenFactory` of `use<Hub>Hub`, `AccessTokenProvider` of the .NET façade (both existed). Nothing checks before a start that one is configured: a token can be missing at run time anyway, and the server's answer says so.
6. **Not read:** `MapHub<T>(…).RequireAuthorization(…)` and other conventions on a hub endpoint; a fallback policy the detector cannot read is no requirement here, as for operations (SW2009 is reported there).


## Addendum (2026-12-01): the operation carries its authorization, and the TypeScript adapter knows it (#266)

`onUnauthorized` of the shipped TypeScript adapter got no arguments, and a request did not say which operation it belonged to. A 401 that means "wrong password" (a sign-in action that answers it itself) and one that means "the session has ended" (the middleware's, under `[Authorize]`) looked the same to it. An application needed a second client without the token for signing in and renewing, and the documentation advised it: on the client with the token, a 401 of the refresh endpoint would call `onUnauthorized` from inside itself.

1. **`RestOperation.Authorization`** (IR addition): the operation's effective authorization, of the type hub methods have (`HubAuthorization` is renamed `Authorization`, the type of both, a breaking change of the IR's public surface; its `Requirements` are the same words). White space is no policy name, as ASP.NET Core reads it. It is made by the reading of decision 1 and of ADR 0032, section 8, in one place: the attributes of the action, the controller and its base classes, `[AllowAnonymous]` winning, a `RequireAuthorization` convention on the controllers (with a policy: the requirement `the policy of the controllers' RequireAuthorization`), else the fallback policy (with more than an authenticated user: `the fallback policy`), detected or configured. The derived arms are made from that value: 401 where it is set, 403 as well where it has requirements. So the two cannot disagree.
2. **An operation is anonymous exactly when no 401 arm is derived from authorization for it** (`Authorization` is null). A 401 the action declares itself does not make it non-anonymous. App-wide authorization that cannot be read (`SW2009`) derives nothing, and leaves the operation anonymous: the same uncertainty, the same answer as for the arms. `SW2009` says so, also that the TypeScript adapter does not call `onUnauthorized` for such an operation. Whether such an operation should rather be taken as not anonymous is open.
3. **A global `AuthorizeFilter` is read:** `Filters.Add(new AuthorizeFilter(…))`, `Filters.Add<AuthorizeFilter>()` or `Add(typeof(AuthorizeFilter))` in the options of `AddControllers`, `AddControllersWithViews`, `AddMvc`, `AddMvcCore`, `AddMvcOptions` or `Configure<MvcOptions>`. Unread, every operation of such a backend was anonymous, and an ended session went unnoticed by `onUnauthorized`. `GlobalAuthorizeFilterPremiseTests` asks a hosted backend with JWT bearer authentication: the filter guards every action without `[AllowAnonymous]` (401 without a token); its policy is combined with the action's attributes (a filter that requires the role staff and `[Authorize(Roles = "admin")]` forbid both a staff user and an admin); and it is no endpoint metadata, so a fallback policy still applies next to it. So it is read like the convention on the controllers, next to the attributes, but leaves the fallback policy in force: no argument is the default policy, a policy's name or a policy with more than an authenticated user adds the requirement `the policy of the global AuthorizeFilter` (403). A filter in a variable, from a method, of a class derived from `AuthorizeFilter`, with the attributes' data as its argument, or added in a helper that is not followed is `SW2009` with the subject `responses.controllerAuthorization`, which, when present, replaces reading the filter as well as the convention. Backends with such a filter get 401 (and 403) arms they did not have.
4. **TypeScript (`typescript`, `vue`, `react`, one runtime):**
   - `HttpRequest.operation: HttpOperation` is required, `HttpOperation` being `{ readonly controller: string; readonly action: string; readonly anonymous: boolean }`, exported by `runtime/http-adapter.ts`, which imports no schema type, so a type of the backend with that name does not collide with it. `controller` is the name of the controller's client in the entry point's `rest` (its client name with a lower-case first letter), `action` the name of the client method: the strings a consumer compares with what the code calls. Each generated method passes a frozen constant of the generated file (`operation$notes$list = Object.freeze({ … })`), so an adapter cannot change it for later requests; a `$` is in no C# name, so the constant can collide with no parameter, type or other constant. A schema type named `Object` is imported under an alias.
   - `onUnauthorized(context: { request; response; operation })`. `request` is the request as the adapter sent it, with its headers merged in, so a callback sees the token that went out and can notice that it was replaced meanwhile. `response` is the 401; the callback reads its body from `clone()`, and the client reads the original when the call resolves to `false`. Concurrent 401s still share one call, which gets the context of the request that started it.
   - **The shipped adapter does not call `onUnauthorized` for an anonymous operation:** the 401 reaches the caller as the operation's arm. The token is still sent. `AnonymousTokenPremiseTests` asks a hosted backend with JWT bearer authentication: an invalid or expired token on an `[AllowAnonymous]` action is ignored (the action answers 200, or its own 401 for a wrong password), and a protected action is challenged. The exception is an `OnAuthenticationFailed` event that writes a 401 itself: it answers an anonymous action too, and the action then fails on the started response, which the server aborts. The documentation names it.
   - An adapter of one's own gets `input.operation` and may decide on it. The entry point passes it on unchanged, also with the token it adds.
5. **.NET:** no change. The client has no counterpart to `onUnauthorized`; a 401 is an arm there, and the caller who handles it knows which method it called.
6. **Hubs:** unchanged. A global `AuthorizeFilter` is an MVC filter and does not guard a hub.

`OperationContextRoundTripTests` runs the generated client in Node against a hosted backend that signs in and issues JWT bearer tokens: a wrong password on the anonymous sign-in is its 401 arm without a call of `onUnauthorized`, a protected operation calls it with the operation, the token that went out and a readable clone of the 401 body, `true` renews through the same client and repeats once, `false` hands over the 401 arm with its body, three requests that fail at once make one call and one renewal, and an adapter of one's own sees each operation.

## Addendum (2026-12-01): authorization that cannot be read counts as required (#266)

Point 2 of the addendum above left an operation anonymous where app-wide authorization is set but cannot be read (`SW2009`): no 401 or 403 arm, `anonymous: true`, and the shipped adapter did not call `onUnauthorized`, although the server answers such an operation with 401 (`UnreadableAuthorizationTests` hosts a backend whose fallback policy is built in a local variable). An ended session went unnoticed. The open question of point 2 is answered by the server.

**Decision:** in exactly the `SW2009` situations, the unreadable setting is a policy of **unknown content** where it applies. An operation it applies to, unless it is `[AllowAnonymous]` (on the action or the controller, with the usual precedence), is not anonymous and gets a 401 and a 403 arm, shaped like the arms of a readable policy with a requirement, with the global bodies where `responses.global` declares them. Its `Authorization` has the requirement `the fallback policy, which could not be read` or `the authorization of every controller, which could not be read`; the flag and the arms still come from one decision (`AuthorizationArms.Of`, then `Arms`), so an operation is anonymous exactly when no 401 arm is derived for it.

Where it applies follows the server, as hosted backends showed (`AppWideResponsesTests`, `GlobalAuthorizeFilterPremiseTests`):

| Unreadable setting | Applies to | Next to an action's own `[Authorize]` |
|---|---|---|
| A fallback policy | Operations without authorization metadata of their own, and only while no convention on the controllers gives them some | Not applied: the action keeps its own arms (a plain `[Authorize]` stays 401 only) |
| `RequireAuthorization(…)` on the controllers or their route group whose argument cannot be read, or controllers mapped (in code that runs at startup) on a group that cannot be followed while a `RequireAuthorization(…)` on a route group is seen | Every operation: it is endpoint metadata, so a fallback policy no longer applies | Combined: a plain `[Authorize]` gets a 403 as well |
| A global `AuthorizeFilter` | Every operation: it is no endpoint metadata, so a fallback policy still applies next to it | Combined: a plain `[Authorize]` gets a 403 as well |

A group that cannot be followed **without** a `RequireAuthorization(…)` on a route group in sight is no authorization that is seen: it stays a warning `SW2009` that says nothing is assumed, and the operations keep what their attributes give them, as the server answers them (`UnfollowableGroupTests`). A helper that maps the controllers on a group and is never called is not read at all: only the code that runs at startup counts, as for service registrations and hub routes.

`SW2009` stays a warning. Its text says what is assumed (authorization of unknown content: 401 and 403 arms, operations not anonymous unless `[AllowAnonymous]`) and which key states the truth: `responses.fallbackAuthorization` or `responses.controllerAuthorization`. With the key set, nothing is read and nothing is assumed, as before.

**Hubs** are unchanged: a hub reads the fallback policy for its connection (addendum of 2026-11-25), and an unreadable one still requires nothing there.

**Consequences:** breaking for backends that see `SW2009` for authorization: their operations under it get 401 and 403 arms (a method that returned its body returns a result), and the TypeScript adapter calls `onUnauthorized` for their 401 again. Backends without `SW2009` are unchanged.
