# ADR 0039: Operations are queries or mutations

Date: 2026-12-01
Status: Accepted

## Context

Some outputs treat an operation differently by what it does to the server's state: a client-side cache keeps the result of a read, shares it between components and sends the request again by itself (when a component mounts, when the window gets the focus, after a reconnect); a write is sent once, when the caller asks, and afterwards the cached reads are refreshed. To generate such an output, the model has to say for each REST operation whether it is a **query** or a **mutation** (#265).

The HTTP method says it most of the time, and not always. A search with a body in a `POST`, a preview or a calculation only reads. A `GET` behind a link that accepts an invitation or confirms an address changes something. Nothing in the action's signature tells these apart.

## Decision

1. **Every `RestOperation` has a `Kind`, `Query` or `Mutation`** (IR addition, `OperationKind`). It is in the model although no output uses it yet, so that the outputs that need it read one decision instead of each making its own. Hub methods are not classified.
2. **The HTTP method is the default.** The safe methods `GET`, `HEAD` and `OPTIONS` are queries; `POST`, `PUT`, `PATCH`, `DELETE` and every other method are mutations. An action with several HTTP methods is one operation, for its first route (`SW2014`), and that route's method is the one classified.
3. **Two attributes say otherwise**, in `SignWeave.Attributes`, on actions only, not inherited, without `Targets`:
   - `[ClientQuery]`: the action only reads, whatever its method.
   - `[ClientMutation]`: the action changes something, whatever its method.
4. **`operations` in `signweave.yaml` says otherwise without touching the source**, for every target:
   ```yaml
   operations:
     queries: [MyApp.Api.ItemsController.Search, "MyApp.Api.ReportsController.Preview*"]
     mutations: [MyApp.Api.InvitationsController.Accept]
   ```
   A pattern is the full name of the controller (namespace, containing types and name, as `include` and `exclude` name a type), a `.` and the action's C# method name: not the route, not a `[ClientRename]` name, with an `Async` suffix as it is written. The globs are those of `include` and `exclude` (`GlobMatcher`): `*` stands for one part between dots, also part of one (`Preview*`), `**` for any number of parts. So `MyApp.Api.ReportsController.*` is every action of that controller, `MyApp.Api.**` every action below the namespace, and `MyApp.Api.*` matches no action (it names a type). A pattern matches every overload of a method. An action of a base class is named by the controller it is served under, as its operation is: `MyApp.Api.ItemsController.List`, not the base class.
5. **The attribute wins over the configuration,** which wins over the method, as for include and exclude (ADR 0004).
6. **What is reported.** The classification is the backend's, so it is settled over every action of every controller, also one a target leaves out, and every target reports the same diagnostics.
   - An attribute that repeats the method's default: warning `SW2034`. It and `SW2035` are about one operation: the subject is the operation's label in the target's run (the controller's client name and the method name), as for the other `SW2xxx`, so they are reported for the actions of the controllers a target generates.
   - A pattern without a wildcard that only repeats the default for what it matches: warning `SW5005`. A pattern that repeats it for some of its matches (one with a wildcard, or one whose overloads have different methods): info `SW5006`, once per pattern, with the count. Listing a whole controller in `queries` is normal; the actions that are queries anyway are no mistake.
   - A query on `PUT`, `PATCH` or `DELETE`, by the attribute or a `queries` pattern: warning `SW2035` per action, also for a wildcard, and obeyed. Not on `POST`, the usual method of a query with a body.
   - Both attributes on one action, or a pattern of each list matching one action: an error that stops the generation and names the action and the patterns. The same pattern in both lists is refused when the file is loaded; a pattern listed twice in one list is `SW5002`.
   - A pattern that matches no action: warning `SW5007` (a method that is no operation, without a route through attribute routing and an HTTP method, does not count, and the message names it), with the nearest action's name or, for a controller's name, the pattern of its actions.
   - A pattern that an attribute overrules for an action, or whose every action carries an attribute that says the same: warning `SW5002`, once per pattern, naming the actions.
   - `[ClientQuery]` or `[ClientMutation]` on a method that is no operation (a hub method, an action no attribute route with an HTTP method reaches, a method an override replaces): `SW4005`. The attributes are not inherited, as `[ClientExclude]` and `[ClientRename]` are not (those are read on the action's last override too): an override is classified by its own attributes. Where one controller serves the overridden action and another its override, `SW4005` names the override the attribute does not reach.
7. **Diagnostics get a severity** (`DiagnosticDescriptor.Severity`, `Warning` or `Info`; ADR 0021 had warnings only). A code has one severity. An info is printed (`info SW5006: …`), never fails `--warnings-as-errors` or a baseline, is never written into a baseline, and MSBuild logs it as a message with its code. Errors stay what they were: an exception that stops the run, without a code.
8. **`inspect --explain` says how each action is classified and why**: the kind, the HTTP method, the rule (`Default`, `Attribute:ClientQuery`, `Attribute:ClientMutation`, `Config:Queries`, `Config:Mutations`), the pattern or the attribute's location, per controller that serves the action. The source of a classification is not in the model; the report has it, as for the filters.

## Why

- **The HTTP method is only a default.** It is right for most actions, and a backend should not have to annotate those.
- **A wrong "query" is the costly direction.** A client re-runs queries by itself and keeps their results; an action that changes something and is taken for a query is sent again without anyone asking, or its result is served from a cache after it changed. A wrong "mutation" only costs a cache. Hence the warning for a query on `PUT`, `PATCH` and `DELETE`, also per action of a wildcard pattern, while a repeated default under a wildcard is only an info.
- **Two attributes rather than one with a flag:** each states positively what the action does (`[ClientQuery]` reads as "this is a query"), there is no value that means "as the method says", and a search for the attribute finds every place of one kind.
- **No inference from the action's body.** Whether the code writes to a database, sends a message or calls another service is not decidable from its source in general; a guess would be wrong in the costly direction as often as in the other, silently.
- **No "both".** An operation is either sent again by itself or not; a third kind would be a mutation to every output that has to decide.
- **No `Targets`.** What an action does to the server's state is the same whichever client calls it.

## What it does not do

- It does not change any generated output: no target uses the classification yet, and the .NET client never will (it calls every operation the same way).
- It classifies no hub method and no minimal API endpoint (those are not read, `SW2021`).
- It does not look at what the action does, and it does not check that a query is idempotent.
- The IR version string stays `0.1.0`; it was not bumped for earlier additions either. (Since #295 there is no IR version: see the addendum below.)

## Addendum (2026-12-04): no IR version (#295)

The model carried an IR version, `ModelHeader.IrVersion`, and every generated file named it in its banner: `// Generated by SignWeave <version> (IR 0.1.0)`. It was `0.1.0` from the first model on and never moved, although the model grew with almost every release (the "IR addition"s of the ADRs), this one included.

1. **The IR version is removed**, not given a meaning for 1.0: from the model header, from the options of the extractor and of every generator, from the MSBuild task and from the banner. The banner keeps the tool version and the do-not-edit line.
2. **Why not a real version:** a version that never moved promised nothing, and nobody read it. The consumers of the model are the generators shipped in the same package; a model is not stored or exchanged between versions, so what matches it is the tool version, which the banner and `ModelHeader.GeneratorVersion` keep.
3. **Files of earlier versions:** a banner that ends with `(IR …)` counts as the line that names the tool version, so `generate --check` reports such a file as written by another version, and the next run overwrites it like any generated file.

## Addendum (2026-12-06): a safe method that only navigates is a mutation (#335)

A `GET` action that answers with a redirect, a challenge, a sign-in or a sign-out was a query by its method. The TanStack Query building blocks (ADR 0041) made a query of it, which TanStack sends again on every mount, window focus and retry: a sign-in or sign-out each time, and a redirect that `fetch` follows, so that the query's data is whatever the target answers (`SW2028`, [Navigation results](../reference/responses.md#navigation-results)).

1. **A new default.** A `GET`, `HEAD` or `OPTIONS` action that answers only with navigations is a mutation by default; the rule in `inspect --explain` is `Navigation`. "Only" is read from the signature and the annotations, as conservatively as the other way round costs: the return type is a navigation result (`RedirectHttpResult`, `ChallengeHttpResult`, `SignInHttpResult`, `SignOutHttpResult`, `RedirectToRouteHttpResult`, the MVC result classes `RedirectResult`, `LocalRedirectResult`, `RedirectToActionResult`, `RedirectToRouteResult`, `RedirectToPageResult`, `ChallengeResult`, `SignInResult`, `SignOutResult`), directly, in a `Task` or `ValueTask`, or a `Results<…>` whose other members are known error results; and no annotation (of the action or the controller), `[Produces]`, API convention or result type of the backend's own (through `IEndpointMetadataProvider`, #333) declares a success status. The classification is settled before the operations are extracted, once for every target, so it reads these sources rather than the final arms. An action with a success body next to a navigation stays a query.
2. **A mutation, not "none".** "No both" of the main part still holds: there is no third kind. A mutation is what every output does with an operation that must not be sent again by itself; the TanStack building blocks give it mutation options. No IR field is added: the kind is the decision, and the report says why.
3. **The configuration and the attributes win as before.** A pattern of `operations.queries` or `[ClientQuery]` makes such an action a query; the configuration comes first in the messages, because it needs no change to the backend. A pattern of `operations.mutations` or `[ClientMutation]` pins it as a mutation: the navigation rule rests on what is annotated, and a success annotation added later (the remedy of `SW2006`) would make it a query again. So on such an action none of them is reported as without effect: no `SW2034`, and the action does not count for `SW5005` and `SW5006`. For every other action these warnings and their texts stay as they were.
4. **Not from the body, still.** An `IActionResult` or `IResult` action that returns `Redirect(…)` is not seen: its return type does not say it, and decision "No inference from the action's body" stands. Such an action stays a query by its method and gets no `SW2028`.
5. **A forbid is not a navigation.** `Forbid()` is the 403 of an action, an arm like any other; that a cookie scheme turns it into a redirect to its access-denied page (and a 401 into one to its login page) is a matter of the scheme for every 401 and 403 arm, not of this classification.
