# ADR 0004: Filter precedence is Attribute > Config > Default

Date: 2026-04-18
Status: Accepted

## Context

Three independent surfaces can include or exclude types, members, and operations from generated output: source-level attributes (`[ClientInclude]`, `[ClientExclude]`, `[ClientRename]`), the `signweave.yaml` config file's `include`/`exclude` rules, and SignWeave's built-in defaults (e.g., strip `CancellationToken` parameters, ignore `[FromServices]`, drop properties marked `[JsonIgnore]`).

Without a documented precedence rule, conflicts between these three sources produce surprising results — a type marked `[ClientExclude]` at the source could silently be re-included by a config glob, or vice versa.

## Decision

Filter resolution applies layers in this order, with later layers losing to earlier ones:

1. Source-level attributes (highest priority — closest to the symbol, most explicit author intent).
2. `signweave.yaml` rules.
3. Built-in defaults (lowest priority).

Every IR node carries a `FilterMetadata` field naming the source of the include/exclude decision (e.g., `Source = "[ClientExclude] on Foo.Bar"`) so that `signweave inspect --explain` can show why something landed where it did.

Note (state of 1.0.0-alpha.9): there is no `signweave inspect` command yet. `FilterMetadata` is recorded on the nodes that are generated; an excluded node is not recorded anywhere (#83). (Since #83 there is: see the addendum "Explaining the decisions" below.)

## Consequences

- Easier: developers can override a config policy at the call site by sticking an attribute on the type, without editing config; the precedence is intuitive ("most local wins") and matches conventions in similar tools.
- Harder: extractors must apply the three layers in the right order and record the winning decision; debugging filter behaviour requires the `inspect` tooling.
- Risky: source-level overrides scattered throughout a large codebase can hide intent and make config-driven policies look broken when they're really being overridden one-off. Mitigated by `FilterMetadata` traceability, which makes every "why isn't X in the output" question answerable.

## Addendum: what `[ClientRename]` means in each place (#56)

The record above says which layer wins. It does not say what a rename does where the attribute may stand, and the attribute was honoured on types, controllers and hubs only; on an action, a hub method and a property it was ignored without a word.

- **A rename is a name in the client and never a change of the wire.** The route, the name SignalR calls a method by and the JSON property name stay what the server reads and writes.
- **A type** (record, class, struct, enum): the emitted type's name, in the TypeScript family also its `Input` type (ADR 0033).
- **An action:** the client method's name, `RestOperation.Name`. Each target applies to it what it applies to every method name (TypeScript lowers the first letter, .NET appends `Async` unless the name ends with it, #228). A renamed action is no overload of its method's name any more, and a rename to the name of another operation is a name collision: ADR 0028, decisions 8 and 9, which came with the naming of overloads (#58) and which this record's rules for hub methods, properties and unusable names complete.
- **A hub method and a method of a receiver interface:** the client method and the subscription. The IR keeps both names (IR addition): `HubMethod.Name` is the name in the client, `HubMethod.InvocationName` the name SignalR uses where the two differ, as `RestParameter` has `Name` and `BinderName` (ADR 0029). A client invokes and subscribes under `InvocationName ?? Name`.
- **A property:** the member's name in a client that has names of its own, `FieldShape.ClientName` (IR addition). `FieldShape.Name` stays the C# name, which the query keys and the naming policy start from.
  - **The .NET client applies it:** the record's property has the client name and a `[JsonPropertyName]` with the wire name, the explicit one or the one the naming policy gives the property's own name. A query member is read from the renamed property and sent under the key the server reads.
  - **The TypeScript family cannot,** without a mapping layer: its types are the JSON the client parses (`JSON.parse(text) as T`) and writes (`JSON.stringify(body)`), and hub payloads go to SignalR as they are. A member with another name would have to be translated in every payload, in both directions, through nested types, generic types and unions. So the rename is not applied there, the extractor sets no client name for such a target, and warning `SW4004` says so. A rename scoped to the .NET targets asks nothing of a TypeScript target and is not reported.
  - **Not on a hub payload's member whose wire name the two surfaces disagree on.** An explicit wire name holds on every surface. Under `SnakeCaseLower` for REST and the camelCase default of the hub protocol, `FirstName` is `first_name` in a response and `firstName` in a hub payload; unrenamed, each serializer's policy gets there, renamed one of the two would be wrong and the value lost. `HubPayloadRenames` takes the client name back for the types a hub method's signature reaches (through fields, bases, variants and type arguments), with `SW4004`. A member with `[JsonPropertyName]` has one name and keeps its rename. The general problem, hub payloads typed with the REST settings, is #62. (Note: since ADR 0036 a type only hubs use is named with the hubs' policy and keeps its renames; `SW4004` is left for a type controllers and hubs both use.)
  - **A property of a form's DTO** is the member of the form's record in .NET (`RestFormField.ClientName`, IR addition); the form key stays. The TypeScript family takes a form as an object keyed by the form keys, so the rename is not applied there, with `SW4004`.
- **A new name has to be one.** The attribute takes any string. A name that is no identifier (a letter or `_`, then letters, digits, `_`) or is a keyword of the target's language is not applied, on a type, a controller, a hub, a method or a property alike, and `SW4005` says why. `FilterContext` decides that in the one place every rename is resolved, so no extractor sees such a name.
- **A rename onto a taken name is a name collision** (#54), with the existing error that stops the generation: two operations of a resource (ADR 0028, decision 9: `OperationCollisions`, which also sees the names overloads are given), two members of a hub's client (a method and an event included: `onClosed` in TypeScript), two members of a record with the members it inherits, a member named like its record, two members of a form's record. Method names are compared as the target emits them, so `List` and `list` clash in TypeScript and not in .NET. Only a clash a rename causes is reported here; two actions that have one name without any rename are named as before.
- **Everything else has no effect and says so,** with warning `SW4005`: `[ClientRename]` on an interface, on a method that is no action, no hub method and no receiver event, on a property that is no member of an emitted type; and `[ClientInclude]`/`[ClientExclude]` on a property. `AttributeEffects` finds them after the extractors have run: every extractor tells the `FilterContext` which symbols it asked about, and an attribute on a symbol nothing asked about is one without effect. *(Note: three places without effect are not reported: `[ClientInclude]` and `[ClientExclude]` on a hub's receiver interface itself, and on a method that is no action, no hub method and no method of a receiver interface; and any of the attributes on a property of an interface.)*
  - A type nothing references is not emitted (#176); an attribute on it or on its properties is unused, not reported. The members of a type that is excluded for the target are not reported either.
- **Not done:** `[ClientExclude]` on a property does not remove the member. Removing a member a server requires breaks requests, and `[JsonIgnore]` already says "not on the wire"; the attribute is reported instead of honoured.

## Addendum: renames in the config (#85)

A type that cannot or should not be annotated (a generated or scaffolded type, one of a project whose source is not the client team's) could only be renamed in its source. A target's `renames` in `signweave.yaml` is the counterpart to a type-level `[ClientRename]`.

- **Syntax:** a mapping under the target, from the full name of a type to its name in that target's client (`MyCompany.Orders.ItemDto: OrderItem`). The key is the name the `include` and `exclude` patterns match: namespace, containing types and name, without type parameters. `Outer+Inner` (the metadata name of a nested type) and `Page<T>` or ``Page`1`` are taken as `Outer.Inner` and `Page`. An entry renames the generic definition, so every `Page<X>` is `Paged<X>`.
- **Exact names only.** A pattern is refused when the file is loaded: a glob gives several types one name, which is a collision by construction. A key without a name, and two keys for one type, are refused too.
- **What it renames:** what a type-level `[ClientRename]` renames: a record, class, struct or enum (with its `Input` type in the TypeScript family), the client of a controller, the client of a hub. Not members: an action and a hub method are renamed with the attribute; a property's name is its wire name in the TypeScript family (addendum above), so a config key for it would need the same per-target exceptions for little use.
- **Precedence** follows this record: the attribute, scoped to the consumer, to its adapter, or unscoped, wins over the config, which wins over the source name. An entry that an attribute overrides with another name is warning `SW5002` (a key without effect), naming the attribute.
- **The same checks as the attribute's,** in the one place every rename is resolved (`FilterContext`): a name that is no identifier, or a keyword of the target's language (TypeScript's reserved words for a type, #243; C#'s), is not applied, as `SW5002` at the entry instead of `SW4005` at an attribute. A name another type, controller or hub has is the collision error (#54), whose hint now names the config too; for operations it still names the attribute only.
- **Validation:** an entry that matches no type something asked about, and is no type of the backend's own projects either, is `SW5004` with the nearest name (as for `responses.global`). An entry for a type the backend has but the client does not (excluded, or referenced by nothing) is not reported, as an attribute on such a type is not.
- **Per target only,** as `include` and `exclude` are; there is no top-level `renames`.
- **Not yet recorded:** where a decision's name came from. The explain report of #83 says it.

## Addendum: explaining the decisions (#83)

The record promised `signweave inspect --explain` and leaned on it for "why is X missing?". The model holds only what is generated, so the question had no answer.

- **The command:** `signweave inspect --explain [<symbol>] --project … [--target …] [--config …] [--json]` (CLI addition). `inspect` is a command of its own because it writes nothing and gates nothing: none of `generate`'s output, warnings or exit codes change, and `generate` refuses `--explain` and `--json`, as `inspect` refuses `--out`, `--check` and the warning flags. `--explain` is required, so a later report of `inspect` gets a flag of its own. The value narrows the report to the full names that contain it, or that a pattern with `*` matches as `include`/`exclude` patterns match.
- **A side channel, not the IR.** An explaining extraction (`ExtractionOptions.Explain`) gives `FilterContext` a `FilterRecorder`; the generation path has none, and every hook is a `Recorder?.…` call, so it records nothing and its model is byte-identical (a test compares the models and warnings of both runs). The result carries a `FilterExplanation` next to the model. `FilterMetadata` stays as it is: the report covers what it was meant for, and removing it would change the IR for nothing.
- **What is recorded:** every decision the filter makes about a type, a controller or a hub (`Resolve`), and about an action, a hub method or an event (`ResolveMember`), with the class decision a member follows; the operations and hub members the extractors built; the hub methods and events the extractor refuses before any filter asks (`SW3004`), with their warning.
- **What is reported,** per symbol: its kind, its full name, a status (`generated`, `excluded` by a filter, `left out` by what comes after the filters), the rule as the filter's token or `Inherited`, `Diagnostic`, `Unreferenced`, `Empty`, and a sentence with where the rule stands: the attribute's file and line, the config pattern and the key it is under (`targets[web].exclude`), the include list that does not match. A symbol the filters keep and the model does not have is matched against the run's warnings by subject (for `SW3002`, `SW3020` to `SW3022` and the like); without one, its kind says why (a type nothing references, #176; a controller or a hub with nothing left). A rename says its name and its source, the attribute's location or the `renames` entry (#85).
- **Not reported:** what the extraction does not read as a type, controller, action, hub or event at all (a method without attribute routing, #230). The text output says so where a narrowed report is empty. Properties and the JSON naming and enum wire-format decisions, which the issue also names, are not in this first version. The members of an excluded controller or hub, which nothing asks about, are listed with the rule of their container; a symbol of a referenced project names the project; locations are relative to the backend project.
- **The JSON form** has stable keys (`kind`, `symbol`, `status`, `rule`, `because`, `diagnostics`, and `pattern`, `location`, `renamedTo`, `renameSource` where they apply); the sentences are for people and may change.
- **Rejected:** `generate --explain`, which would mix a report into a command whose output CI parses; a `signweave.report.json` written next to the output, which every run would rewrite and `--check` would have to ignore. The MSBuild path has no interactive output; it can run the CLI.

## Addendum: how much a target gets (#409)

`--explain` answers why one symbol is in a client. It does not show that a broad `include` pattern put whole controllers into a client that never calls them: its counts mix types, controllers, actions, hubs and events, and say nothing per controller.

- **The command:** `signweave inspect --summary --project … [--target …] [--config …] [--json]` (CLI addition), the flag of its own that the addendum of #83 left for a further report. Per target it gives the number of operations and hubs, and one line per controller with its number of operations. `generate` refuses the flag and keeps its output.
- **Exclusive with `--explain`,** and one of the two is required. Each report has its own form and its own JSON, and `--explain` takes a symbol that narrows it, which has no meaning for the counts. Both at once are an error that says so (exit code 2).
- **Counted from the model,** `Model.Rest[].Operations` and `Model.Hubs`, which is what the adapters generate from, not from the entries of `--explain`. Those are symbols of the source: an action of a base class is one entry however many controllers serve it, and a client has one method per controller. A test compares the counts with the members of the generated TypeScript and .NET clients.
- **An operation that streams its response counts,** since every target has a member with its URL (ADR 0021, addendum).
- **Controllers are named by their full names,** as the patterns of `include` and `exclude` match them, because leaving one out is the likely next step. The model has only the name of the client, so the extraction hands the full names over next to it, inside the tool; the IR and the public API of `SignWeave.Roslyn` stay as they are.
- **The JSON form** has stable keys: `targets[]` with `target`, `adapter`, `operations`, `hubs` and `controllers[]`, and there `controller`, `operations` and, for a renamed one, `renamedTo`, as in the report of `--explain`.
- **No limit and no gate.** The report has no threshold that fails a run; a script can read the JSON.
