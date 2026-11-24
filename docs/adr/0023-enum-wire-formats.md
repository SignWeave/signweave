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
6. **Scope:** the REST surface. Hub payloads follow when SignalR JSON settings are modelled (#62).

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
