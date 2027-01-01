[Documentation](../README.md) › Reference

# Serialization settings

The JSON a backend writes depends on how its serializers are configured, so SignWeave reads that configuration from the backend's source ([ADR 0009](../adr/0009-enum-naming-from-programcs.md), [ADR 0015](../adr/0015-json-detector-framework-defaults.md), [ADR 0023](../adr/0023-enum-wire-formats.md)).

## What is detected

| Setting | Read from | Without it |
|---|---|---|
| Property naming policy | `PropertyNamingPolicy` set on the options in the `AddJsonOptions` lambda (the lambda's parameter, or a local that holds its options), or in a helper method the lambda calls | camelCase, the default of ASP.NET Core |
| Enum format | `JsonStringEnumConverter` (with its naming policy) added to `Converters` there, for every enum, or `JsonStringEnumConverter<T>` for the enum `T` alone; a `[JsonConverter]` on the enum or on a property; `[JsonStringEnumMemberName]` on a member | numbers |
| Ignore condition | `DefaultIgnoreCondition` there; `[JsonIgnore(Condition = …)]` on a property | every property is written |
| A property's wire name | `[JsonPropertyName]` | the naming policy applied to the C# name |
| Numbers as strings | `NumberHandling` there; `[JsonNumberHandling]` on a property or a class | plain JSON numbers |
| Fields and read-only members | `IncludeFields`, `IgnoreReadOnlyFields` and `IgnoreReadOnlyProperties` there (`true` or `false`; anything else is warning `SW1004`); `[JsonInclude]` on a field or a non-public property | public properties, read-only ones included ([Request and response shapes](request-and-response-shapes.md)) |

- **No registration at all** (no `AddControllers`, `AddControllersWithViews`, `AddMvc` or `AddJsonOptions` in the project SignWeave reads) is warning `SW1001` for REST: the names are then taken as written in C#. For SignalR without `AddSignalR` or `AddJsonProtocol`, for a backend with hubs, the warning is the same, but the JSON hub protocol's defaults (camelCase) are assumed. `AddSignalR()` alone is no such case: its defaults are known.
- **Naming policies:** every built-in policy of `JsonNamingPolicy` is read (`CamelCase`, `SnakeCaseLower`, `SnakeCaseUpper`, `KebabCaseLower`, `KebabCaseUpper`), for `PropertyNamingPolicy` and for the policy passed to `JsonStringEnumConverter`. `PropertyNamingPolicy = null` and a converter without a policy mean the names as written in C#.
  - **A policy that cannot be evaluated from the source** is warning `SW1003`: an instance of a class of your own (`new MyPolicy()`), a variable, a method call, a condition. SignWeave does not run your code, so it cannot know what such a policy makes of a name. The names are then taken as written, and the warning names the key that says what the policy does: `serialization.rest.propertyNaming` or `serialization.rest.enumNaming`, described below. A policy that none of the values describes cannot be expressed; give the members their names with `[JsonPropertyName]` or `[JsonStringEnumMemberName]` then.
  - **`DictionaryKeyPolicy` is not read.** It changes the keys of a dictionary the server writes (not the ones it reads), which are data: a dictionary is `{ [key: string]: V }` in TypeScript and an `IReadOnlyDictionary` in .NET whatever its keys are. The .NET client sets no such policy, so it sends the keys you give it. The web defaults have none.
- **`DefaultIgnoreCondition` is read only as a member of `JsonIgnoreCondition`** (`JsonIgnoreCondition.WhenWritingNull`). A variable, a method call or a condition is not read, and there is no warning: every property is then taken as always written. Set `serialization.rest.defaultIgnoreCondition` in that case, for hubs `serialization.signalR.defaultIgnoreCondition` ([below](#forcing-the-rest-json-options-escape-hatch)).
- **`JsonStringEnumConverter<T>` in the options** makes `T` a string enum with the policy passed to it, and no other enum:

  <!-- illustration: backend configuration that is detected -->
  ```csharp
  services.AddControllers().AddJsonOptions(o =>
      o.JsonSerializerOptions.Converters.Add(new JsonStringEnumConverter<Priority>(JsonNamingPolicy.CamelCase)));
  ```

  - **The converters are asked in the order of the list,** by the serializer and so by SignWeave, and the first that takes an enum decides: `JsonStringEnumConverter<Priority>` in front of `JsonStringEnumConverter` decides for `Priority`, behind it it is never asked. Of two for one enum, and of two for every enum, the first decides. `Converters.Insert(0, …)` puts a converter in front.
  - **Precedence** is that of every converter in the options: over a `[JsonConverter]` on the enum, under one on a property. `[JsonStringEnumMemberName]` wins over its policy. `serialization.rest.enumNaming` replaces the converters in the options and a `[JsonConverter]` on the enum; a `[JsonConverter]` on a property and `[JsonStringEnumMemberName]` win over it too.
  - **A policy that cannot be evaluated** is warning `SW1003` with the enum as its subject; the names are taken as written.
  - **Read from `AddJsonOptions`** and `services.Configure<Microsoft.AspNetCore.Mvc.JsonOptions>(…)` (also `PostConfigure`), which set the same options, and from `ConfigureHttpJsonOptions` for the comparison below. In `AddJsonProtocol` it applies to the types only hubs use ([Hubs](#hubs-addjsonprotocol)).
  - **A generic helper** is read for the enum it is called with: `static void AddEnum<T>(JsonSerializerOptions o) => o.Converters.Add(new JsonStringEnumConverter<T>())`, called as `AddEnum<Priority>(o.JsonSerializerOptions)`, converts `Priority`. Where the type parameter is not the helper's own (a generic class), warning `SW1004` names the helper.
  - **A converter that is not created in the call** (a variable, a field, a class derived from the converter) is read by its type: which enum it converts is known, its naming policy is not, which is warning `SW1003`.
  - **In .NET** the enum has `[JsonStringEnumMemberName]` on the members whose name the client's own converter would write differently. A property of that enum with a `[JsonConverter(typeof(JsonStringEnumConverter))]` of its own writes the names as written on the server, so the client's property names a generated converter for exactly that (`PriorityNamesAsWrittenConverter`). TypeScript types such a property with the names as written.
  - **Found and not read is warning `SW1004`:** an `Insert` at an index that is no constant (the converter is taken as the first), and a source-generation context with `UseStringEnumConverter = true` among the options' resolvers (`TypeInfoResolver`, `TypeInfoResolverChain`), which writes the enums it serves as names; which enums those are is not read. Put `[JsonConverter(typeof(JsonStringEnumConverter<T>))]` on the enum for those.
  - **Not read:** `JsonNumberEnumConverter<T>` in the options.
- **An enum the server writes by name** is, in TypeScript, the union of its wire names and a const object of the same name with them under the member names, in the order of the members (#370, [ADR 0023](../adr/0023-enum-wire-formats.md), addendum of 2026-12-09):

  <!-- illustration: the generated form of an enum that is a string on the wire -->
  ```ts
  export const Tide = {
      Low: "low",
      MidWater: "mid_water",
      High: "high",
  } as const;
  export type Tide = "low" | "mid_water" | "high";
  ```

  The object has the values at run time, for the options of a select or a check of a value; `Tide.Low` is the wire name `"low"`. It is the form an integer enum has (below), so a caller imports the name with `import { Tide }` to use the object. The type is the union it was, and an import of the type only leaves nothing of the object in a bundle. With the example backend, whose `NoteColor` is camelCase:

  <!-- snippet: tests/SignWeave.Docs.Tests/Examples/typescript/enums.ts#enum-values -->
  ```ts
  // The values of a string enum at run time: its wire names, typed NoteColor.
  export const colorOptions: NoteColor[] = Object.values(NoteColor);   // ["plain", "yellow", "red"]

  export function isNoteColor(value: string): value is NoteColor {
      return (Object.values(NoteColor) as string[]).includes(value);
  }

  export const highlight: NoteColor = NoteColor.Yellow;                // "yellow"
  ```

  A schema library takes the object as it is: zod 4's `z.enum(NoteColor)` and zod 3's `z.nativeEnum(NoteColor)` check a value against the wire names and infer `NoteColor`; not for a `[Flags]` enum, whose combinations and numbers they refuse.
  - **A `[Flags]` enum's object** has the names of its members, which a combination is made of (`[Access.Read, Access.Write].join(", ")`), not every value of its type, which stays `string | number`.
  - **Members that share a number** (`enum Dup { Alpha = 1, Beta = 1 }`): the server writes the first name and reads each, so the object and the type list every name; a value the server sent is never `Dup.Beta`.
  - **An enum without members** (`enum Empty { }`): its type is `number` and its object is empty. No name stands for a value of it, and the server writes such a value as its number, in a body and over a hub. Two limits: with `allowIntegerValues: false` on the converter the server neither writes nor reads it, and model binding takes no value of it from a route or a query (a 400 for every number).
  - **Values kept by hand under the enum's name** next to an import of its type (`import type { Tide } from "./schema"; const Tide = [...]`) no longer compile since #370: the import conflicts with the generated value, TS2440. Delete them and import the generated object (`import { Tide } from "./schema"`), or import the type under another name (`import type { Tide as TideType }`).
  - **Two members with one wire name** (`Calm` and `calm` under a policy) are two keys of it; `Object.values` has it twice.
  - **An enum called `eval` or `arguments`** has the type alone: strict mode gives no const that name.
  - **A property whose own converter writes the enum otherwise** has the values at that property as its type; the object has the enum's own wire names.
- **A `[Flags]` enum the server writes as names** is written as the names of the members that are set, joined by `", "` (`"read, may-write"`), and a value no names stand for (a bit no member has, or 0 without a member for it) as its number. In TypeScript it is `string | number`, with a doc comment that lists the names; a path, query or form value is written by the C# names, which model binding reads, each name looked up. A converter with `allowIntegerValues: false` refuses the number, which SignWeave does not read, so the type keeps it. The .NET client has the enum with `[Flags]`, which its serializer writes and reads the same way (#236, ADR 0023).
- **An enum the server writes as a number** is, in TypeScript, a const object with the member names and a type of the same name with their numbers:

  <!-- illustration: the generated form of an enum that is a number on the wire -->
  ```ts
  export const Priority = {
      Low: 0,
      High: 1,
  } as const;
  export type Priority = (typeof Priority)[keyof typeof Priority];
  ```

  A caller writes `Priority.Low` and types a value as `Priority`, as with an enum; it imports the name with `import { Priority }`, not `import type`, to use the members. Nothing in it needs more than erasing the types, so it compiles under `erasableSyntaxOnly`, `isolatedModules` and `verbatimModuleSyntax`. A `[Flags]` enum is typed `number`, because a combination of flags is the number of no member. The .NET client has a plain `enum`.
  - **The underlying type** (`enum Size : long`, `byte` to `ulong`) is kept in the .NET client, which reads and writes every member exactly.
  - **A member beyond 2^53 - 1** (in either direction) is beyond the integers JavaScript has without gaps. System.Text.Json writes it as a JSON number with all its digits, and warning `SW4006` names the enum and says what happens to each such member:
    - **A number no double is** (`9007199254740993`, `long.MaxValue`): `JSON.parse` reads a neighbouring number. The member is left out of the enum's object, where a comment names it, and the enum is typed `number`.
    - **A number a double has** (a power of two such as `1L << 60`): the member stays and a value from the server is that member. Sent back, JavaScript writes it with at most 17 significant digits and zeros after them (`1152921504606847000`), which the server reads as another number.
    - **A `[Flags]` enum:** a combination beyond 2^53 loses precision as well.
    - **To have every member in every client,** write the enum as a string (`[JsonConverter(typeof(JsonStringEnumConverter))]` on it): a string enum is held by its name, and where a route constraint asks for its number (`{size:long}`) the client writes the exact digits. A property that writes such a string enum as a number (`JsonNumberEnumConverter<T>`) is a `number` there, and `SW4006` names the property.
- **Numbers the server writes as strings** (`WriteAsString`) are `` `${number}` `` in TypeScript, where the client receives them, and a `double` the server may write as `"NaN"` or `"Infinity"` has those names too. What the client sends stays `number` ([ADR 0042](../adr/0042-json-model-gaps.md)). The .NET client reads them with its options or a `[JsonNumberHandling]` on the record's property.
  - **To calculate with such a value,** convert it: `Number(reading.count)`. A JavaScript number holds integers exactly only up to 2^53, and about 15 digits in all. For a `long`, a `ulong` or a `decimal` beyond that, use `BigInt(reading.id)` or a decimal library instead.
  - **The runtime type counts, not the declared one.** `[JsonNumberHandling]` on a class is not inherited. When an action declares a base with the attribute and returns a derived class, the server writes plain numbers for it. SignWeave sees only the declared type and cannot know this.
- **Bytes:** System.Text.Json writes and reads a `byte[]`, a `ReadOnlyMemory<byte>` and a `Memory<byte>` as one Base64 string. In TypeScript such a member, body, response or hub argument is a `string`, and a field's doc comment says that it holds Base64 text (`atob`/`btoa`, or `Uint8Array.fromBase64` where the runtime has it, convert). In .NET it is a `byte[]`. Every other collection of bytes (`List<byte>`, `IEnumerable<byte>`, `byte?[]`) is an array of numbers on the wire and in both clients. Model binding has no binder for the two memory types: an action that reads one from the route, the query or a form fails whatever is sent, which warning `SW2020` reports. Use `byte[]` there.
- **A wire name that is no identifier** (`x-id`, `1st`, every multi-word name under a kebab-case policy) is a quoted key in the TypeScript types, `"created-at": string`, which a caller reads as `item["created-at"]`. The same holds for a discriminator's property name. The .NET record keeps the C# name and carries the wire name in `[JsonPropertyName]`, or leaves it to the naming policy of its serializer options.
- **Hub payloads have the hubs' settings,** below.

## Hubs: `AddJsonProtocol`

A hub writes and reads its payloads with the options of the JSON hub protocol, `AddSignalR().AddJsonProtocol(o => o.PayloadSerializerOptions…)`, not with those of `AddJsonOptions` ([ADR 0036](../adr/0036-hub-json-options.md)). Everything in the table above is read there the same way: the naming policy, the enum converters (`JsonStringEnumConverter`, `JsonStringEnumConverter<T>`), the ignore condition, also through a helper. `AddSignalR()` without `AddJsonProtocol` has the framework's defaults, which are those of the controllers: camelCase, enums as numbers, every property written. Only `AddJsonProtocol` is read: options set with `services.Configure<JsonHubProtocolOptions>(…)` are not seen, and there is no warning. Move them into `AddJsonProtocol`, or pin the naming, the enum format and the ignore condition under `serialization.signalR` ([below](#forcing-the-rest-json-options-escape-hatch)). Where no `AddSignalR` is found at all, it is called where SignWeave does not read (a hub cannot run without it): these defaults are assumed, with warning `SW1001`.

- **A type only hubs use** (a parameter or the result of a hub method or of an event, and what it references) has the hubs' settings: its property names, its enum format, the keys a payload may leave out. A backend with hubs and no controllers gets camelCase names.
- **A type only controllers use** has the REST settings, as before.
- **A type both use** is one type, with the REST settings. Where the hubs write it alike, nothing else changes. Where they write it differently (`'orderId' for REST and 'order_id' for hubs`, an enum that is a string for MVC and a number for the hub, numbers that are strings for one side only), a hub method or event that reaches the type, through its parameters, result or arguments and their fields, bases, variants and elements, would be typed wrongly on the wire, and is left out of the hub client with warning `SW3022`; the REST client is generated as it is. In .NET only a difference of an enum's names or format, or of which members are on the wire, counts, because each hub connection has options of its own: they read the hubs' numbers too. Configure both alike, from one helper (as in the next section); the classic case, a string enum for MVC only, needs `AddSignalR().AddJsonProtocol(o => o.PayloadSerializerOptions.Converters.Add(new JsonStringEnumConverter()))`. `serialization.signalR.*` (below) is for options SignWeave reads wrongly, not for hiding a real difference. Where one of the two registrations is not found at all (`SW1001`), nothing is left out, and such a type has the REST settings.
- **The .NET façade** builds each hub connection with `AddJsonProtocol` and the hubs' naming policy, enum converter and number handling, where they are not the SignalR client's defaults. A hub's `Configure` in the options can change them further.

## `TypedResults` and `Results<…>` in controllers: two JSON option sets

A controller action that returns `IResult` (`TypedResults.Ok(…)`, `Results<Ok<T>, NotFound>`, …) writes its response with the **HTTP JSON options** (`ConfigureHttpJsonOptions`), not with `AddJsonOptions`. Request bodies and `ActionResult<T>` responses always use `AddJsonOptions`. SignWeave types the client with `AddJsonOptions`, so configure both alike, ideally from one helper:

<!-- snippet: tests/SignWeave.Docs.Tests/Backend/Notebook.cs#json-options -->
```csharp
public static IMvcBuilder AddBackend(IServiceCollection services)
{
    services.AddSingleton<NoteStore>();
    services.AddSingleton<AttachmentStore>();
    services.AddSingleton<TokenStore>();
    services.AddAuthentication(Scheme).AddScheme<AuthenticationSchemeOptions, BearerTokens>(Scheme, null);
    services.AddAuthorization();

    // One helper for all three serializers: SignWeave reads the settings from here.
    services.ConfigureHttpJsonOptions(o => ConfigureJson(o.SerializerOptions));
    services.AddSignalR().AddJsonProtocol(o => ConfigureJson(o.PayloadSerializerOptions));
    return services.AddControllers().AddJsonOptions(o => ConfigureJson(o.JsonSerializerOptions));
}

private static void ConfigureJson(JsonSerializerOptions o)
    => o.Converters.Add(new JsonStringEnumConverter(JsonNamingPolicy.CamelCase));
```

When the two differ in property naming, enum format, ignore condition, the members on the wire or how numbers are written, generation reports warning `SW1002` with the affected operations (ADR 0025, ADR 0042). `Results.Json(…)` in a controller uses the HTTP JSON options as well. `TypedResults.Problem(…)` uses them too, unless `AddProblemDetails()` is called after `AddControllers()`: then a controller with `[ApiController]` writes the problem with the MVC options, and one without writes no body ([the order of the calls](responses.md#the-order-of-addproblemdetails-and-addcontrollers)).

## Forcing the REST JSON options (escape hatch)

Normally `JsonOptionsDetector` reads your backend's `Program.cs` to infer the REST
client's JSON property- and enum-naming policy and the ignore condition. When detection is wrong — or can't run
(e.g. an isolated consumer-project build where the backend's `Program.cs` isn't in the
compilation, or a `JsonStringEnumConverter` registered through an indirection the
detector can't trace, such as copying converters from a shared `JsonSerializerOptions`
in a loop) — pin it explicitly:

```yaml
serialization:
  rest:
    propertyNaming: camelCase   # asWritten | camelCase | PascalCase | snake_case | kebab-case | SCREAMING_SNAKE_CASE | SCREAMING-KEBAB-CASE
    enumNaming: camelCase       # the same values
    defaultIgnoreCondition: whenWritingNull   # never | whenWritingNull | whenWritingDefault
```

Precedence is **config override > detector > framework default**, independently for
`propertyNaming` and `enumNaming`. Setting `propertyNaming` forces the emitted property
casing regardless of what detection would infer. Setting `enumNaming` forces **string**
enum emission (not numeric) with that casing, regardless of whether the detector found a
`JsonStringEnumConverter` registration — pinning a naming policy is itself the signal
that the enum is meant to be a string on the wire. A `[JsonConverter]` on a property and
`[JsonStringEnumMemberName]` still win over it. The values are matched without regard to
case, `_` and `-` (`snake_case`, `snakeCase` and `SnakeCase` are the same); the names System.Text.Json has for its policies are accepted too (`SnakeCaseLower`, `SnakeCaseUpper`, `KebabCaseLower`, `KebabCaseUpper`). Either override suppresses the "no
JSON registration detected" fallback warning for the REST surface. Leaving a key unset
keeps detection unchanged for it. `defaultIgnoreCondition` is the serializer's
`DefaultIgnoreCondition`: it decides which response fields are optional (see
[Optional fields](request-and-response-shapes.md#optional-fields)), wins over detection in the same way, and does not
suppress that warning, because it says nothing about names.

`PascalCase` and `asWritten` differ for a name that is not declared with an upper-case first letter: `asWritten` is the C# name (`id` stays `id`), `PascalCase` that name with its first letter in upper case (`id` is `Id`), which is what a policy of your own writes that capitalises names (`SW1003` suggests the override for it). System.Text.Json has no such policy, so the .NET client declares one (`Internal/PascalCaseNamingPolicy.cs`) and its JSON options and hub connections use it; the TypeScript types have the same names (#238).

`serialization.signalR` has the same three keys, with the same precedence, for the hubs' options
(`AddJsonProtocol`, [Hubs](#hubs-addjsonprotocol)); a naming key there ends `SW1001` for SignalR.
Each block says nothing about the other surface:

```yaml
serialization:
  signalR:
    propertyNaming: snake_case
    enumNaming: asWritten       # string enums, names as written in C#
```
