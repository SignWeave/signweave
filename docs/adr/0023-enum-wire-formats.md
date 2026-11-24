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
