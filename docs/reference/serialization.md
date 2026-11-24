[Documentation](../README.md) › Reference

# Serialization settings

The JSON a backend writes depends on how its serializers are configured, so SignWeave reads that configuration from the backend's source ([ADR 0009](../adr/0009-enum-naming-from-programcs.md), [ADR 0015](../adr/0015-json-detector-framework-defaults.md), [ADR 0023](../adr/0023-enum-wire-formats.md)).

## What is detected

| Setting | Read from | Without it |
|---|---|---|
| Property naming policy | `PropertyNamingPolicy` in the `AddJsonOptions` lambda, or in a helper method the lambda calls | camelCase, the default of ASP.NET Core |
| Enum format | `JsonStringEnumConverter` (with its naming policy) added to `Converters` there; a `[JsonConverter]` on the enum or on a property; `[JsonStringEnumMemberName]` on a member | numbers |
| Ignore condition | `DefaultIgnoreCondition` there; `[JsonIgnore(Condition = …)]` on a property | every property is written |
| A property's wire name | `[JsonPropertyName]` | the naming policy applied to the C# name |

- **No registration at all** (no `AddControllers`, `AddControllersWithViews`, `AddMvc` or `AddJsonOptions` in the project SignWeave reads) is warning `SW1001` for REST: the names are then taken as written in C#. The same holds for SignalR without `AddSignalR` or `AddJsonProtocol`.
- **Naming policies:** `CamelCase`, `SnakeCaseLower`, `KebabCaseLower` and `SnakeCaseUpper` of `JsonNamingPolicy` are recognised. Another policy, or one of your own, is not, and is mapped wrongly without a warning (#164); pin the policy as described below.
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
- **Bytes:** System.Text.Json writes and reads a `byte[]`, a `ReadOnlyMemory<byte>` and a `Memory<byte>` as one Base64 string. In TypeScript such a member, body, response or hub argument is a `string`, and a field's doc comment says that it holds Base64 text (`atob`/`btoa`, or `Uint8Array.fromBase64` where the runtime has it, convert). In .NET it is a `byte[]`. Every other collection of bytes (`List<byte>`, `IEnumerable<byte>`, `byte?[]`) is an array of numbers on the wire and in both clients. Model binding has no binder for the two memory types: an action that reads one from the route, the query or a form fails whatever is sent, which warning `SW2020` reports. Use `byte[]` there.
- **A wire name that is no identifier** (`x-id`, `1st`, every multi-word name under a kebab-case policy) is a quoted key in the TypeScript types, `"created-at": string`, which a caller reads as `item["created-at"]`. The same holds for a discriminator's property name. The .NET record keeps the C# name and carries the wire name in `[JsonPropertyName]`, or leaves it to the naming policy of its serializer options.
- **Hub payloads are typed with the REST settings.** What `AddJsonProtocol` configures is detected but not applied yet (#62). Configure both serializers alike, as below.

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

When the two differ in property naming, enum format or ignore condition, generation reports warning `SW1002` with the affected operations (ADR 0025).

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
    propertyNaming: camelCase   # asWritten | camelCase | PascalCase | snake_case | kebab-case | SCREAMING_SNAKE_CASE
    enumNaming: camelCase       # the same values
    defaultIgnoreCondition: whenWritingNull   # never | whenWritingNull | whenWritingDefault
```

Precedence is **config override > detector > framework default**, independently for
`propertyNaming` and `enumNaming`. Setting `propertyNaming` forces the emitted property
casing regardless of what detection would infer. Setting `enumNaming` forces **string**
enum emission (not numeric) with that casing, regardless of whether the detector found a
`JsonStringEnumConverter` registration — pinning a naming policy is itself the signal
that the enum is meant to be a string on the wire. The values are matched without regard to
case, `_` and `-` (`snake_case`, `snakeCase` and `SnakeCase` are the same). Either override suppresses the "no
JSON registration detected" fallback warning for the REST surface. Leaving a key unset
keeps detection unchanged for it. `defaultIgnoreCondition` is the serializer's
`DefaultIgnoreCondition`: it decides which response fields are optional (see
[Optional fields](request-and-response-shapes.md#optional-fields)), wins over detection in the same way, and does not
suppress that warning, because it says nothing about names. Scope is REST only — `serialization.signalR.*` is
parsed and validated but not yet applied to generated output.
