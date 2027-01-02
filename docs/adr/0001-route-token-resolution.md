# ADR 0001: Route token resolution and `RouteOptions.LowercaseUrls`

Date: 2026-07-03, extended 2026-11-24 (#57)
Status: Accepted

This record shares the number 0001 with [IR in C#, templates in Scriban](0001-ir-csharp-templates-scriban.md); it keeps it so existing links stay valid.

## Context

ASP.NET Core supports route template tokens such as `[controller]` and `[action]`
in `[Route]` attributes, and `[Route("api/[controller]")]` is common.  Before
this fix, SignWeave emitted the token verbatim: the paths had a literal
`[controller]`, which no route answers.

Additionally, ASP.NET's `RouteOptions.LowercaseUrls = true` instructs the
framework to lower-case the computed URL segments.  For a backend that sets
this option the generated client must produce lowercase paths as well.

## Decision

1. **Resolve tokens in the extraction layer.**  `RestExtractor` already computes
   the controller segment (class name stripped of `"Controller"` suffix) to
   derive the client resource name.  We reuse that segment to substitute
   `[controller]` in the route prefix (class-level `[Route]`) and per-operation
   paths (`[HttpGet("{id}")]` etc.) at extraction time, before the IR is
   written.

2. **Scope lowercasing to the substituted segment + literal text; never
   `{param}` placeholder names.**  A whole-string `ToLowerInvariant()` on the
   operation path would corrupt `{orderId}` → `{orderid}`, breaking
   parameter binding.  The literal parts of the template are lowercased when
   `LowercaseUrls=true`, a token's value included; placeholders are left intact
   (`RouteTemplate.Parse` tells the two apart).

3. **New config surface: `SignWeaveConfig.RouteOptions.LowercaseUrls`.**
   Default is `false` (matches ASP.NET's own default).  Consumers who set
   `options.LowercaseUrls = true` in their server startup must also set it in
   `signweave.yaml` so the generated client matches.

4. **`[action]` and `[area]` are resolved too (#57),** the way MVC replaces
   tokens when it reads the controllers.  `RouteTokenRoundTripTests` pins what
   the framework does.

   - **`[action]`** is the action's name: the name `[ActionName("…")]` gives,
     taken as it is, else the method's name without a trailing `Async`
     (`MvcOptions.SuppressAsyncSuffixInActionNames`, which is `true` by
     default).  A backend that turns the option off says so with the new key
     `routeOptions.suppressAsyncSuffixInActionNames: false`, as it does for
     `lowercaseUrls`.
   - **`[area]`** is the value of `[Area("…")]` on the action, else on the
     controller or the nearest base class that has one.
   - **`[controller]`** is the class name without a trailing `Controller`, in
     any case of the suffix.
   - **A token's name is matched without regard to case** (`[Controller]`,
     `[ACTION]`), and **`[[` and `]]` are a literal bracket each**, also inside
     a constraint (`{id:regex(^[[a-c]]+$)}`): the IR has the template MVC hands
     to routing, with single brackets.

5. **A prefix whose tokens depend on the action is part of the operation's
   path.**  With `[Route("api/[controller]/[action]")]` the prefix differs per
   action, and so it does for an action with an `[Area]` of its own.  Such an
   operation has its whole path in `RestOperation.Path`, as an absolute path
   (leading `/`), and where every action is like that the resource's
   `RoutePrefix` is empty.  The IR shape is unchanged; the emitters already
   join the two.

6. **A token without a known value leaves its action out, with `SW2011`.**
   That is `[area]` without an `[Area]`, and the token of any other route value
   attribute (a custom `IRouteValueProvider`), whose key and value are set in
   the attribute's own code and are not read.  MVC refuses to start with a
   token it has no value for, so a token that is left over is one SignWeave
   does not know; a path with the token as written would be wrong.

## Consequences

- **Positive:** Generated paths now match the live server, without a literal
  `[controller]`; the camelCase of `{orderId}` is preserved.
- **Positive:** Opt-in lowercasing via config keeps the default non-breaking.
- **Positive (#57):** `[action]` and `[area]` routes can be called.  Their
  paths used to contain the token as written, which no route answers.
- **Negative (minor):** Consumers must mirror their server's `LowercaseUrls`
  and `SuppressAsyncSuffixInActionNames` settings in `signweave.yaml`; mismatch
  silently produces wrong paths.  `LowercaseUrls` only changes the links the
  server writes, not what it matches, so a mismatch there still reaches the
  action; a wrong suffix setting does not.
- **Not read:** tokens of custom route value attributes (`SW2011`).  Tokens
  in a `[Route]` on an action are replaced like those of its HTTP method
  attribute (#227).
- **Deferred:** `[ProducesResponseType]` attribute reading for dynamic status
  codes (since done, ADR 0019).

## Addendum (2026-12-09): `LowercaseUrls` is read from the source (#361)

Decision 3 made `routeOptions.lowercaseUrls` the only way to say the switch, and a backend that set it got paths as written, without a warning. Measured with .NET 10 (`RouteOptionsRoundTripTests`):

- **What the server accepts** does not change with any of the three switches of `RouteOptions`: a path in any case, with or without a trailing slash, a query key in any case.
- **What it writes** does: `LowercaseUrls` lower-cases the links it generates (`Url.Action`, `LinkGenerator`) and the paths ApiExplorer describes, so the OpenAPI document; the names of placeholders stay. `LowercaseQueryStrings` lower-cases the query of a link, its values included, also without `LowercaseUrls`. `AppendTrailingSlash` puts a `/` before the query of a link; ApiExplorer is not affected.

Decision:

1. **`LowercaseUrls` is read only where it is certain.** A wrong `true` changes paths that are right as written, silently; a wrong `false` is what the client had before. So the paths are lower-cased only where every place that configures the default `RouteOptions` in code that is read assigns the constant `true`, unconditionally, and nothing that configures them is unread. The places: `AddRouting(…)`, `Configure<RouteOptions>(…)` and its relatives, `AddOptions<RouteOptions>().Configure(…)`, with a lambda, a method group or a helper of the source one level deep (`ConfigurationLambda`, as `ApiBehaviorOptions` are read, ADR 0035), and a class that implements `IConfigureOptions<RouteOptions>` where a registration of it is seen. Code that is read: the top-level statements, a method or local function the source names, and `ConfigureServices`/`Configure{Environment}Services`, which ASP.NET Core calls by convention. Named options of another name are not read; routing uses the default instance.
2. **Wherever it is doubtful, the paths stay as written and `SW2039` names `routeOptions.lowercaseUrls`:** an assignment or a configuring call under a condition or inside `#if`; a value that is no constant; constants that contradict each other; a delegate from elsewhere; options bound from configuration (`Configure<RouteOptions>(section)`, `Bind`, `BindConfiguration`); options handed to a method without source that is not ASP.NET Core's own; a registration of `IConfigureOptions<RouteOptions>` whose implementation is no class of the source; a name that is no constant. There is no model of the order: a `PostConfigure` runs after every `Configure`, an options class after or before a lambda as registered, and contradicting constants are a doubt in any order. A new code, because `SW2009` is about the responses' keys and `SW1004` about JSON.
3. **The key wins,** in either direction, and ends the warning, as the keys of `serialization` and `responses` replace their detection. `LowercaseUrls` of `SignWeave.Config.RouteOptions` is `bool?`, so that a block without the key still reads the source.
4. **`LowercaseQueryStrings` and `AppendTrailingSlash` stay out.** The config does not model them, the server accepts what the client sends without them, and reading them would invent output nobody asked for.

Consequences: a backend that sets `LowercaseUrls = true` in that certain form and has no `routeOptions.lowercaseUrls` gets lower-case paths (`/Signals` becomes `/signals`). Every request still arrives; compared URLs (request mocks, logs, caches) change. `lowercaseUrls: false` keeps the old paths. Not seen, and so neither read nor warned about: a call in a referenced project (a shared `AddServiceDefaults()`), a helper two calls deep, a method nobody in the source calls, an options class nobody registers. Whether code that the source names actually runs is not followed. The server's links also lower-case the route values (`/signals/abc` for `AbC`); the client sends a caller's values as they are.

## Addendum (2027-01-02): `SuppressAsyncSuffixInActionNames` is read from the source (#380)

Decision 3 made `routeOptions.suppressAsyncSuffixInActionNames` the only way to say the switch. A backend that sets `MvcOptions.SuppressAsyncSuffixInActionNames = false` and has no key got `/reports/Monthly` for `MonthlyAsync()` under `[action]`, which it answers with 404, and nothing warned.

The rule of `LowercaseUrls` (#361) does not fit: there a wrong value changes only the case of a path that arrives anyway, so every way of configuring `RouteOptions` that is not read is a doubt. `MvcOptions` are configured in every second backend, by packages too, and hardly ever with this switch. A wrong value is a 404 in either direction.

Decision:

1. **The assignments to the switch are the start,** in the backend and in the projects it references. Of each, the source says whether the startup code runs it: always, maybe, or never. A backend that never mentions the switch has ASP.NET Core's default, `true`, without a warning, however else it configures `MvcOptions`.
2. **Always** is what the way back from the assignment to the program shows: the options are the parameter of a lambda or of a method that a call is given which configures `MvcOptions` for the default name (`AddControllers`, `AddMvcOptions`, `Configure<MvcOptions>`, `AddOptions<MvcOptions>().Configure`), or of the `Configure` method of an options class that a call registers; that call stands in the top-level statements, in `Main`, in `ConfigureServices` of a startup class, or in a method that is always called from there, through any number of methods. Nothing on the way is under a condition, in `#if`, in a loop or a `try`, or behind an early `return`. In the top-level statements and in `Main` a `try` and an early `return` do not count: where the program is left before the statement, there is no server either.
3. **Never:** a method that nobody calls, an options class that only such a method registers, and options of another name.
4. **Maybe** is everything else: a condition, a lambda in a variable or handed to a method of the backend's own, a method that is called through an interface, `Configure{Environment}Services`, an options class that no call names.
5. **The value** is certain where all that always or maybe runs agrees with each other, and, where nothing always sets it, with the default. So `= true` under a condition is no doubt. Otherwise the default stays and the new warning `SW2040` names the key, the place, and an action whose path depends on it.
6. **Only where it matters:** the switch is read, and the warning given, where the route of an action of a controller in the client whose name ends in `Async` has an `[action]` token and no `[ActionName]`.
7. **The key wins,** in either direction. `SuppressAsyncSuffixInActionNames` of `SignWeave.Config.RouteOptions` is `bool?` now, so that a block without the key still reads the source.

Not seen: options bound from configuration (`Configure<MvcOptions>(section)`), and a package that sets the switch.

Consequences: a backend that keeps the suffix, and has no key, gets the paths it serves. A wrong path that nobody has called so far becomes right; no path of a backend that leaves the switch alone changes.
