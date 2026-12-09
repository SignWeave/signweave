# ADR 0023: Enum wire formats follow System.Text.Json's converter precedence

Date: 2026-10-01
Status: Accepted

## Context

An enum's wire format was decided only by the global JSON options (#117). It was a string when a `JsonStringEnumConverter` was registered in `AddJsonOptions` or `serialization.rest.enumNaming` forced it, and an integer otherwise.

System.Text.Json also honours three attributes:
- `[JsonConverter(typeof(JsonStringEnumConverter))]` or `JsonStringEnumConverter<T>` on the enum type;
- the same on a property;
- `[JsonStringEnumMemberName("…")]` on members (.NET 9+).

Generated clients therefore typed such enums as integers while the wire carried strings. A TypeScript comparison against the wrong values was always false, and the .NET client threw `JsonException` on deserialization.

System.Text.Json picks an enum converter in this order:

1. `[JsonConverter]` on the property;
2. a converter in the options;
3. `[JsonConverter]` on the type.

`[JsonStringEnumMemberName]` overrides a member's name whenever the string format applies, including over a naming policy.

## Decision

1. **The enum's own format** (`EnumType.WireFormat`) follows the options first, then the type:
   - A converter in the options, or the `enumNaming` override, wins.
   - Otherwise a type-level converter decides:
     - `JsonStringEnumConverter`/`<T>`: strings as written (an attribute can't pass a naming policy);
     - `JsonNumberEnumConverter<T>`: integers;
     - a subclass of the string converter: strings with the policy passed by its parameterless constructor's `base(JsonNamingPolicy.X)`. If that policy can't be read, names are taken as written and warning `SW4003` is reported.
   - Without either, enums are integers.
2. **Explicit member names:** `[JsonStringEnumMemberName]` is recorded as `EnumMember.ExplicitWireName` (IR addition). It wins over any naming policy wherever a string is written.
3. **Property-level converters:** recorded as the use-site override `FieldShape.EnumWireFormat` (IR addition).
   - A property-level string converter writes names as written (explicit names first).
   - A subclass there is taken as written with `SW4003`, since a naming policy at property level isn't supported.
4. **TypeScript:**
   - A string enum is the union of its wire names; an integer enum is a `const enum` (replaced by a const object and a type, see the addendum of #211 below).
   - A field whose override differs from the enum's own format is typed as the literal union of the values on the wire at that field: the names as written, or the integer values.
5. **.NET:**
   - The client mirrors the server. A string enum gets the type-level string converter; the options converter, when the backend registers one, still takes precedence with its policy.
   - A property-level override becomes the same `[property: JsonConverter(…)]` on the generated property.
   - Members get `[JsonStringEnumMemberName]` for explicit names, and for a type-level naming policy that only the options could otherwise express.
   - Because that attribute needs System.Text.Json 9, the generated project references STJ 9 for `netstandard2.0` and `net8.0` (and `Microsoft.Bcl.AsyncInterfaces` 9 for `netstandard2.0`, which STJ 9 requires) only when it emits such an attribute. Otherwise it stays on STJ 8.
6. **Scope:** the REST surface. Hub payloads follow when SignalR JSON settings are modelled (#62). (Note: ADR 0036 does; an enum only hubs use has the format of `AddJsonProtocol`, with the same precedence.)

## Consequences

- **Enums match the wire** for every converter placement System.Text.Json supports, except a naming policy passed in ways the extractor can't read, which `SW4003` reports.
- **Breaking for clients of such backends:**
  - an enum with a type-level string converter changes from a TypeScript `const enum` / numeric .NET enum to strings;
  - a field with a property-level converter changes its type in TypeScript.
  - Both used to be wrong on the wire.
- **The STJ 9 dependency appears only where it's needed.**

## Addendum: an integer enum in TypeScript is a const object and a type (#211)

Decision 4 made an integer enum a `const enum`. That is not erasable syntax:

- Under `erasableSyntaxOnly`, which Node's type stripping needs and newer project templates set, it is error TS1294.
- Under `isolatedModules` and `verbatimModuleSyntax`, which Vite and esbuild projects use, a `const enum` of another file cannot be inlined, and bundlers treat it differently.

**An integer enum is emitted as a const object for the names and a type for the numbers:**

```ts
export const Priority = {
    Low: 0,
    High: 1,
} as const;
export type Priority = (typeof Priority)[keyof typeof Priority];
```

- **`Priority.Low` and the type `Priority` keep working** for a caller. The object exists at run time, so the name is imported as a value where its members are used.
- **The type is the union of the members' numbers.** A switch over the members is exhaustive, and a number that is no member is refused, where a numeric enum accepted every `number`. Two members with one number are two names of it; a negative number is a literal like any other.
- **A `[Flags]` enum is typed `number`.** A combination (`Access.Read | Access.Write`) is the number of no member, so the union of the members would refuse what the server sends and reads. The IR says which enums these are: `EnumType.IsFlags` (IR addition). The object with the names is emitted all the same.
- **Generated code never names a member.** The lookups for URL values (ADR 0029) are maps from and to the literals, and a field with a property-level converter is a union of literals, so nothing else in the output changes.
- **Not kept:** a member as a type of its own (`Priority.Low` in a type position), which an enum has and an object does not; `typeof Priority.Low` says the same.

## Addendum: the underlying type, and members JavaScript has no number for (#234)

An enum's number was a `long` in the model and an `int` in every client. A `ulong` member above `long.MaxValue` crashed the extraction, and a `long` enum did not compile in the .NET client (CS0266). `WideEnumRoundTripTests` asks the real serializer and the real model binder: System.Text.Json writes an integer enum of every underlying type as a JSON number with all its digits (`18446744073709551615`), and model binding reads such a member by that number and by its name.

- **The model has the underlying type:** `EnumType.UnderlyingType` (IR addition), `int` by default. `EnumMember.IntegerValue` stays 64 bits; for a `ulong` enum they are the bits of the unsigned number, and `EnumType.NumberOf` gives the number.
- **.NET declares it** (`public enum Size : long`), for every type but `int`, and writes a member's number in that type. Nothing else changes: the serializer and `ToString("D")` do the rest.
- **TypeScript keeps `number`.** A JSON number is a double as soon as `JSON.parse` has read it, before any generated code sees it, so a `bigint` or a string in the type would describe something the client never holds; reading it exactly would take a JSON parser of the client's own. Beyond 2^53 - 1 a double has only some integers, and `WideEnumTests` runs what follows from that in Node:
  - **A member whose number no double is is left out of the const object.** A literal `9223372036854775807` is the number 9223372036854775808 in JavaScript, so the object would silently hold another value than the server's. The member stands there as a comment. Such an enum is typed `number`, like a `[Flags]` enum: the neighbouring number that arrives is the number of no member. The same holds for the literal union of a field with a property-level number converter.
  - **A member whose number a double has stays, however large** (`1L << 60`, `long.MinValue`): leaving it out would take away a member that is read correctly. What is lost is the way back: `JSON.stringify` and `String` write the shortest digits that name the double, 17 at most, so 2^60 is sent as `1152921504606847000`, which the server reads as a number without a member. The client does not correct that; the warning says it.
  - **Warning `SW4006`** names the enum and says for each member which of the two it is, and for a `[Flags]` enum that a combination beyond 2^53 loses precision. It is reported for an enum whose own format is the number, and for a property whose converter writes a string enum as a number. It is reported for every target, as a warning of the extraction is; the .NET client loses nothing.
  - **A string enum has every member.** Where a route constraint asks for its number (ADR 0029), the lookup holds a number beyond the safe integers as a string of its digits. That is not a `bigint` literal, which needs ES2020: the generated code sets no minimum target. The lookup from number to name, for an integer enum behind a constraint only names pass, has no entry for a member no double is: the key would be a neighbour.

## Addendum: `JsonStringEnumConverter<T>` in the options (#233)

Decision 1 knew one converter in the options, the non-generic `JsonStringEnumConverter`, which converts every enum. The generic one, which trimming- and AOT-friendly setups use, converts `T` alone. It was not recognised, so `T` was typed as a number while the server wrote names (`EnumConverterOptionsPremiseTests` asks the real serializer).

- **`T` is a string enum with the policy passed to the converter,** and no other enum changes. It is the enum's own format (`EnumType.WireFormat`); the IR is unchanged.
- **The serializer asks the converters of the options in the order of the list,** and the first that takes the type converts it. So `JsonStringEnumConverter<T>` decides for `T` when it stands before the converter for every enum, and is never asked behind it; of two for one enum, and of two for every enum, the first decides (the detector used to take the last non-generic one). The detector keeps the list as the code leaves it: `Add` appends, `Insert` with a constant index inserts, and the converters of a helper stand where the helper is called. `JsonContext.StringEnumsEnabled` and `DefaultEnumNaming` keep describing the converter for every enum alone.
- **The precedence of decision 1 holds for it:** over a `[JsonConverter]` on the enum, under one on a property, and `[JsonStringEnumMemberName]` over its policy. The `enumNaming` override replaces it.
- **A policy that cannot be evaluated** is `SW1003` with the enum as its subject. No key of `signweave.yaml` describes one enum, so the message points to `[JsonStringEnumMemberName]`.
- **The HTTP JSON options (ADR 0025)** are compared enum by enum: `SW1002` names the enums whose format the two option sets differ in. The same format reached in two ways is no difference.
- **.NET:** the client's options carry at most the converter for every enum. A member whose name that converter (or, without it, the type-level attribute) would write differently gets `[JsonStringEnumMemberName]`, as for a type-level naming policy (decision 5).
  - **A property-level string converter needs a converter of the client's own then.** `[JsonStringEnumMemberName]` wins at the property too, so the framework's converter there wrote the policy's names where the server writes the names as written: a `JsonException` on every response, and a request the server refuses. An enum that has such names and is used at such a property gets a generated `<Enum>NamesAsWrittenConverter`, which reads and writes the explicit or the C# name, reads a name in any case and a number, and writes the number of a value that is no member, as the framework's converter does without a policy. The property names it. A `[Flags]` enum keeps the framework's converter. This repairs the same failure for a converter subclass on the enum.
  - **A `[Flags]` enum is generated with `[Flags]`** (`EnumType.IsFlags`). Without it the serializer writes a combination as a number, which a converter with `allowIntegerValues: false` refuses.
- **SignalR:** what `AddJsonProtocol` registers is applied to nothing yet (decision 6, #62). (Note: it is since ADR 0036.)
- **What sets the options is read wherever it is common:** `AddJsonOptions`, and `Configure<Microsoft.AspNetCore.Mvc.JsonOptions>` / `PostConfigure`, which set the same options (that holds for every JSON setting, not only converters).
- **A converter is read by its type, not by how it is written.** `new JsonStringEnumConverter<T>(…)` in the call gives its policy as well. A converter in a variable or a field, and a class derived from the framework's, say which enums they convert; their policy is `SW1003`. A qualified `new System.Text.Json.Serialization.JsonStringEnumConverter<T>()` used to be read as the converter for every enum.
- **A generic helper** (`AddEnum<T>(options)`) is followed with the type argument of the call. A type parameter the call does not name (that of a generic class) is never taken for an enum called `T`.
- **Found and not read is a warning, not a wrong type in silence:** `SW1004` for that type parameter, for an `Insert` whose index is no constant (taken as the first), and for a source-generation context with `UseStringEnumConverter = true` among the options' resolvers, which the premise test shows to write names for the enums it serves. Which types a context serves is not read.
- **Not read:** `JsonNumberEnumConverter<T>` in the options.

## Addendum: a `[Flags]` enum written as names (#236)

A `[Flags]` enum under a string converter was typed in TypeScript as the union of its members' names, so a combination was outside the type. `StringFlagsRoundTripTests` asks the serializer, model binding and a hub:

- **Written:** the names of the members that are set, under the converter's naming policy (an explicit `[JsonStringEnumMemberName]` as it is), in the order of their numbers, joined by `", "`: `"read, may-write, runAll"`. A value no names stand for (a bit no member has, 0 without a member for it) is its number, `9`; a converter with `allowIntegerValues: false` refuses to write it.
- **Read:** the names in any order, case and spacing, and a number where the converter allows one. A member with an explicit name is not read by its C# name.
- **Model binding** (a path, a query and a form value) reads the C# names with `Enum.Parse`, in any case, and a number, and refuses a bit no member has (400).

Decisions:

1. **TypeScript types such an enum as `string | number`,** in every position, with a doc comment that says the format and lists the names. Code that took a value as one of the single names has to accept a combination now. A property whose own converter writes such an enum as names is `string | number`, one that writes it as a number `number`. The IR is unchanged: `allowIntegerValues` is not read, so `number` stays in the type where the converter refuses it.
2. **TypeScript writes a path, a query and a form value by the C# names:** the value is split at `,`, each name looked up in the lookup of ADR 0029, and the names joined by `", "`. A number is written as it is.
3. **.NET** keeps its `[Flags]` enum (addendum #233), which the serializer writes and reads as the server does, by the server's names, and a URL value by `ToString()`, the C# names. Tests now check it for combinations, explicit names, a value without names, a path, a query and a hub.

## Addendum (2026-12-09): a string enum has its values at run time (#370)

A string enum was a type only in TypeScript, `export type Tide = "low" | "mid_water" | "high"`, while an integer enum has had an object with its members since #211. A form that offers the values in a select, or validates against them, kept them by hand next to the generated type.

**A string enum is emitted as a const object of its wire names under the member names, next to the type it was:**

```ts
export const Tide = {
    Low: "low",
    MidWater: "mid_water",
    High: "high",
} as const;
export type Tide = "low" | "mid_water" | "high";
```

- **The form of the integer enum's object** (addendum #211): the enum's own name, the C# member names as keys, in declaration order, each member's doc comment on its key. The values are the wire names (decision 2 and the naming policy): what the server writes and reads, and what the type holds. `Tide.Low` is a `Tide` either way.
- **The type is unchanged,** the literal union, not `(typeof Tide)[keyof typeof Tide]`. Every place that names it, every import, and every generated file stays as it was: they import the schema with `import type`, and the entry point does not re-export it. A caller imports the name as a value (`import { Tide }`) where it uses the object, as for an integer enum. A type and a const of one name are legal and erasable (`erasableSyntaxOnly`, `isolatedModules`, `verbatimModuleSyntax`), as #211 measured. typescript-eslint's `strict` preset has nothing against them; the rule `@typescript-eslint/no-redeclare` (measured with 8.74.0) reports them, as it does an integer enum's, and no preset turns it on.
- **Always, without an option.** The object is a module-level `const` with an object literal, which a bundler drops where nothing uses it. Measured with esbuild 0.28.2: a caller that imports the type only (`import type`, or `import { Tide }` used as a type) has nothing of the object in its bundle, and one that uses `Tide.Low` has that object and none of the other enums'.
- **Measured with the tools a caller uses** (TypeScript 6.0.3, zod 3.25.76 and 4.6.7): `Object.values(Tide)` is a `Tide[]`, for the options of a select; zod 4's `z.enum(Tide)` and zod 3's `z.nativeEnum(Tide)` infer `Tide` and refuse a C# name such as `"Low"`. Not for a `[Flags]` enum: they refuse the combinations (`"read, may_write"`) and the numbers its server writes. zod 3's `z.enum` takes a tuple, `z.enum([Tide.Low, Tide.MidWater, Tide.High])` or `Object.values(Tide)` cast to `[Tide, ...Tide[]]`.
- **What each case emits:**
  - **A `[Flags]` enum** keeps its type, `string | number` (addendum #236), and has the object with the names of its members, as an integer `[Flags]` enum has the numbers: the names a combination is made of (`[Access.Read, Access.MayWrite].join(", ")`), not every value of the type. Its doc comment says so.
  - **Members that share a number** (`enum Dup { Alpha = 1, Beta = 1 }`): the server writes the first name for it (`"alpha"`) and reads each. The object and the type list every name, because the server accepts them; a value the server sent is never `Dup.Beta`.
  - **Two members with one wire name** (`Calm` and `calm` under a policy) are two keys of one value; `Object.values` has it twice. The type, the union, has it twice as well, as before.
  - **A member called `__proto__`** is a computed key (`["__proto__"]`), as in the entry point (#270): written plainly it would set the object's prototype and be no property.
  - **An enum only hubs use** has the hubs' names (ADR 0036), as its type has.
  - **An enum called `eval` or `arguments`** keeps the type alone. A const cannot be called so in strict mode, and such a string enum was valid before (#243); an integer enum of that name fails extraction, as it did.
  - **An enum excluded by a filter** is not in the model, so it has neither.
  - **A property whose converter writes the enum otherwise** keeps its literal union of the values at that property (decision 4); the object holds the enum's own wire names.
- **Breaking where a caller kept the values by hand under the enum's name** next to an import of the type from `schema.ts` (`import type { Tide } from "./schema"; const Tide = ["low", "mid_water", "high"] as const;`): the module now exports a value of that name, and the import conflicts with the local const, TS2440, which `import type` does not prevent. The same holds for `import { Tide }` used as a type only, without `verbatimModuleSyntax`. It is a compile error, nothing changes at run time. The way out is to delete the hand-written values and import the generated ones (`import { Tide } from "./schema"`), or to import the type under another name (`import type { Tide as TideType }`). The form stays one for all enums, the integer enum's; a name of its own for the values of a string enum (`TideValues`) would have avoided the conflict, at the price of two forms. Everything else is unchanged: the type, every generated file (they import the schema with `import type` and declare no value of an enum's name), and the .NET client.
