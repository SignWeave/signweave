# Findings: openapi-typescript vs TypedSignalR.Client.TypeScript

Zwei TS-Code-Generation-Wege gegen ein ASP.NET-10-Backend, das identische DTOs über REST und SignalR bedient. Alles direkt aus dem Spike reproduzierbar — siehe `frontend/demo.ts`.

## TL;DR

**TypedSignalR.Client.TypeScript kann `openapi-typescript` nicht ablösen** — weder für Full-Stack noch für reine SignalR-Kopplung ohne Pitfalls. Es hat eigene Stärken (typed Hub-Proxies, typed Receiver), aber Einschränkungen bei Polymorphismus, Nullable-Semantik und nicht-trivialen Typen. Der beste Weg ist eine **Kombination** mit bewusster Arbeitsteilung.

## Konkrete Funde, live reproduziert

### 🔴 1. `DateOnly` / `TimeOnly` → Generator crasht hart

```
System.InvalidOperationException: System.DateOnly is not supported.
```

OpenAPI emittiert sie sauber als `string`. TypedSignalR/Tapper bricht die Transpilation komplett ab, kein Output entsteht. Als .NET-6+-Datetime-Typen kommen sie oft vor — blockierend für ein Team, das diese nutzt.

### 🔴 2. Polymorphismus geht verloren

C#:
```csharp
[JsonPolymorphic(TypeDiscriminatorPropertyName = "$type")]
[JsonDerivedType(typeof(TextContent), "text")]
[JsonDerivedType(typeof(ImageContent), "image")]
public abstract record RichContent;
```

**OpenAPI-Output** (korrekt mit Discriminator):
```ts
RichContent: components["schemas"]["RichContentTextContent"] | components["schemas"]["RichContentImageContent"];
RichContentTextContent: { $type?: "text"; body: string; };
RichContentImageContent: { $type?: "image"; url: string; width: number; ... };
```
→ Narrowing via `if (msg.$type === "text") msg.body` funktioniert.

**TypedSignalR-Output** (Discriminator weg):
```ts
export type RichContent = {}  // leer!
export type TextContent = { body: string } & RichContent
export type ImageContent = { url: string; ... } & RichContent
```
→ `ChatMessage.content: RichContent` ist effektiv `{}`. Kein Narrowing möglich. Zur Laufzeit weißt du nicht, ob's Text oder Bild ist — ohne manuellen Cast. **Type-Safety komplett verloren** bei polymorphen Payloads.

### 🔴 3. Enum-Casing ignoriert `JsonNamingPolicy`

Backend:
```csharp
[JsonConverter(typeof(JsonStringEnumConverter))]
public enum MessageKind { Text, Image, System }

// Program.cs
.AddJsonOptions(o => o.Converters.Add(
    new JsonStringEnumConverter(JsonNamingPolicy.CamelCase)));
```

**Wire-JSON:** `{"kind": "text"}`  ← camelCase

**Beide Generatoren emittieren PascalCase:**
```ts
// OpenAPI:     MessageKind: "Text" | "Image" | "System"
// TypedSignalR: type MessageKind = "Text" | "Image" | "System"
```

→ Dein TS-Check erlaubt `message.kind === "Text"`, aber zur Laufzeit ist `message.kind === "text"` — **immer `false`**. Schlimmster Kind Pitfall: kein Fehler im Typecheck, stilles Falschverhalten. (Das ist nicht TypedSignalRs Schuld, sondern wie der OpenAPI-Generator in ASP.NET die Namenspolicy für Enum-Converter ignoriert — und TypedSignalR liest nur die C#-Namen.)

### 🟡 4. Integer-Enum (ohne String-Converter): beide Generatoren falsch, verschieden falsch

```csharp
public enum PlayerStatus { Offline, Online, Away }
```

- **OpenAPI:** `"type": "integer"` → TS: `PlayerStatus: number` — alle Info weg
- **TypedSignalR:** `type PlayerStatus = "Offline" | "Online" | "Away"` — hübsch, aber Wire ist `0|1|2`!

→ Team muss sich entscheiden: **immer `JsonStringEnumConverter` forcieren**, dann liegt nur noch Fund #3 an.

### 🟡 5. Nullable-Semantik divergiert: `null` vs `undefined`

C#-Record: `public record Player(..., string? Nickname, int? Rank)` — `nickname` ist im `required[]` der OpenAPI-Spec, weil der C#-Compiler es als vorhanden erwartet (nur ihr Wert kann `null` sein).

- **OpenAPI:** `nickname: null | string` (explizites `null`)
- **TypedSignalR:** `nickname?: string` (optional, = `string | undefined`)

**Wire sendet:** `{"nickname": null}` (Key vorhanden, Wert null).

→ TypedSignalR-Seite: TS glaubt `undefined`, Runtime hat `null`. `if (p.nickname === undefined)` ist `false`. `p.nickname ?? 'foo'` funktioniert zufällig (beide nullish), aber `p.nickname !== undefined` ist irreführend.

### 🟡 6. Nullable in Hub-Argumenten wird erased

C#: `Task<Page<ChatMessage>> GetHistory(Guid roomId, int pageSize, string? cursor)`

TypedSignalR: `getHistory(roomId: string, pageSize: number, cursor: string): Promise<...>`

→ Der Nullable-Marker am `cursor`-Parameter verschwindet. Client kann `null` nicht übergeben ohne Cast, obwohl der Server ihn so erwartet. Kleines Ärgernis, aber inkonsistent.

### 🟡 7. `List<string?>` → `string[]`: Null-Entries erased

Eine Liste mit nullable-Elementen wird in TypedSignalR zu `string[]`. OpenAPI hätte `(string | null)[]` — also korrekt.

### 🔴 8. SignalR-only Typen fehlen in OpenAPI komplett

`TagSet` wird von keinem REST-Controller referenziert, nur intern von SignalR. **Ist nicht in der OpenAPI-Spec.** openapi-typescript kennt den Typ gar nicht.

→ TypedSignalR emittiert alle mit `[TranspilationSource]` markierten Typen. Aber `[TranspilationSource]` musst du auf jeden Typ setzen → analoger Boilerplate, nur C#-seitig.

### 🟠 9. `.NET 10 OpenAPI` emittiert `int32` als `["integer", "string"]`

Konsequenz: openapi-typescript macht `score: number | string`. Das ist ein Quirk der 10.0 OpenAPI-Emission (Schutz vor JS-Number-Precision bei >53-Bit?) und wirkt sich negativ auf Ergonomie aus. TypedSignalR bleibt sauber bei `number`.

### 🟢 10. Was TypedSignalR *gut* macht

- **Typed Hub-Proxy**: `hub.send(message)` statt `connection.invoke("Send", message)`. Refactor-sicher, Rename benennt um.
- **Typed Receiver**: `register(connection, { onMessage: (m) => ... })` statt `connection.on("OnMessage", fn)`. Renamed Event → Compile-Error.
- **Return-Values typisiert**: `const history: Page<ChatMessage> = await hub.getHistory(...)`.
- **Generic-Types erhalten**: `Page<T>` bleibt generisch (OpenAPI muss es konkretisieren: `PageOfChatMessage`).

### 🟢 11. Was openapi-typescript *gut* macht

- **REST-Endpoints als Paths** (mit Request-Bodies, Query-Parameters, Responses).
- **Discriminated Unions** funktionieren.
- **Nullable = explicit null**, nicht undefined-mapping.
- **Format-Annotationen** (`/** Format: uuid */`, `/** Format: date-time */`) — nützlich für Runtime-Validation-Layers.

## Verdict: Kann TypedSignalR openapi-typescript ablösen?

**Nein**, aus drei Gründen:
1. Keine REST-Endpoints (kein Äquivalent zu `paths` / `operations`).
2. Polymorphismus kaputt → sobald du Discriminated Unions nutzt, verlierst du Type-Safety.
3. `DateOnly`/`TimeOnly` blockieren die Generator-Ausführung.

## Empfohlener Workflow

**Beide nebeneinander, mit klaren Grenzen:**

| Aspekt | Wer macht's |
|---|---|
| REST-Client + Route-Types | `openapi-typescript` |
| DTO-Types (geteilt REST+SignalR) | `openapi-typescript` (Quelle of truth) |
| SignalR Hub-Proxy + typed `invoke` | `TypedSignalR.Client.TypeScript` |
| SignalR typed `on`-Handler | `TypedSignalR.Client.TypeScript` |

**Um Duplikat-Types aus TypedSignalR zu vermeiden:** TypedSignalR hat ein Flag `--attribute true`, das nur explizit attributierte Typen emittiert. Attributiere dann **nur Hub/Receiver-Interfaces**, keine Datentypen — und im Hub-Client importierst du die DTOs aus dem openapi-typescript-Output. Im aktuellen Stand (1.17.0) ist dieser Attribute-Mode aber nicht perfekt — die Generator-Output-Dateien referenzieren `import { X } from '../SpikeBackend.Contracts'` hart. Du bräuchtest ein Post-Processing-Script, das die Imports umschreibt auf `import type { components } from '../generated-openapi/schema'` und `components['schemas']['X']` nutzt.

## Sofort machbare Qualitäts-Mitigations

1. **`JsonStringEnumConverter` mit expliziter Naming Policy für BEIDE Seiten:**
   ```csharp
   .AddJsonOptions(o => o.Converters.Add(new JsonStringEnumConverter(JsonNamingPolicy.CamelCase)));
   .AddJsonProtocol(o => o.PayloadSerializerOptions.Converters.Add(
       new JsonStringEnumConverter(JsonNamingPolicy.CamelCase)));
   ```
   → Aber: Post-Processing-Script nötig, das die OpenAPI-Spec-Enum-Werte von PascalCase auf camelCase mappt. Sonst bleibt Pitfall #3. Alternativ: ein Transformer in ASP.NET der beim Schema-Export die Namenspolicy anwendet.

2. **Alle DTO-Nullables konsequent:** Entweder `string?` (nullable) oder `string` + Default `""`. Keine Mischung. Dann ist die `null`/`undefined`-Divergenz vorhersehbar.

3. **Kein `DateOnly`/`TimeOnly`** in Hub-Payloads. `DateTimeOffset` als Standard.

4. **Polymorphie** nur in REST-Responses verwenden, nicht in SignalR-Events. Oder bei SignalR manuell tagged-unions modellieren (`interface TextEvent { type: "text"; body: string; }` explizit).

5. **Compat-Tests** wie in `frontend/demo.ts`, als Build-Gate in der CI — eine Handvoll Zeilen, fängt stille Drifts vor dem Merge.

## Output-Struktur im Spike

- `backend/backend.json` — OpenAPI-Spec, von MSBuild emittiert
- `frontend/generated-openapi/schema.ts` — von `openapi-typescript` erzeugt
- `frontend/generated-signalr/` — von `tsrts` erzeugt (Types + Hub-Proxy)
- `frontend/demo.ts` — demonstriert die Konflikte live; `npm run typecheck` ist grün mit `@ts-expect-error`-Markern an den konkreten Bruchstellen
