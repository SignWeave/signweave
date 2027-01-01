[Documentation](../README.md) › Reference

# Files

Downloads and uploads ([ADR 0026](../adr/0026-binary-bodies.md), [ADR 0034](../adr/0034-shipped-http-adapter-options-and-file-response.md)). The guide [Upload and download a file](../guides/files.md) shows the code.

## File downloads

An operation that answers with a file has a binary response:
- `TypedResults.File` or `Stream` (`File*HttpResult`, `PushStreamHttpResult`), also as a `Results<…>` arm;
- an MVC `FileResult` or one of its subclasses, also as `ActionResult<T>`;
- a returned `Stream`;
- `[ProducesResponseType(typeof(FileResult), 200, "image/png")]` on an `IActionResult`.

| Target | Type | Notes |
|---|---|---|
| TypeScript, Vue, React | `FileResponse` | `fileName`, `contentType`, `size`, and the body through `stream()` or `blob()`, read once. In a multi-status union the arm is `{ status: 200; body: FileResponse }`. |
| .NET | `FileResponse` | `Content` (a `Stream`), `ContentType`, `FileName`, `Length`. The response is read as soon as its headers arrive, and the `FileResponse` owns it: **dispose it**. In a union the arm is `Ok(FileResponse Value)`. |

The examples use the attachments controller of the guide [Upload and download a file](../guides/files.md), whose `Export` action answers with a CSV file.

<!-- snippet: tests/SignWeave.Docs.Tests/Examples/typescript/files.ts#file-response -->
```ts
export async function describeExport(attachments: AttachmentsClient): Promise<string> {
    const file = await ok(attachments.export());
    const name = file.fileName;          // "attachments.csv", from Content-Disposition; undefined without one
    const type = file.contentType;       // "text/csv", or null
    const size = file.size;              // bytes, from Content-Length; undefined without one, or when compressed

    await file.stream().cancel();        // only the headers were wanted: this lets go of the connection
    return `${name} (${type}, ${size} bytes)`;
}
```

<!-- snippet: tests/SignWeave.Docs.Tests/Examples/typescript/files.ts#download-stream -->
```ts
export async function downloadTo(attachments: AttachmentsClient, id: number, target: WritableStream<Uint8Array>): Promise<boolean> {
    const result = await attachments.download(id);
    if (result.unexpected || result.status !== 200) return false;      // 404: no such attachment

    // A large file, without holding it in memory.
    await result.body.stream().pipeTo(target);
    return true;
}
```

<!-- snippet: tests/SignWeave.Docs.Tests/Examples/dotnet/QueryAndFiles.cs#download -->
```csharp
public static async Task<string> SaveExportAsync(INotebookClient client, string folder)
{
    await using var file = await client.Rest.Attachments.ExportAsync().EnsureSuccess();   // a FileResponse owns the response: dispose it
    var path = Path.Combine(folder, Path.GetFileName(file.FileName ?? "export.csv"));

    await using var target = File.Create(path);
    await file.Content.CopyToAsync(target);                  // the body, as a stream
    return path;
}
```

**The TypeScript `FileResponse`:**

- **Nothing is read until you ask.** The method returns when the headers are there. `stream()` and `blob()` read the body, and it can be read once: a second call of either throws a `TypeError`.
- **A failure while the body arrives comes from `blob()` or from reading the stream,** not from the method: a connection that breaks halfway, or an abort. Put those calls inside the `try` as well.
- **`fileName`** is `filename*` if the header has it, else `filename`, and of either only the last path segment: a server that sends `../../x` or `C:\dir\x` names the file `x`. It is still a name the server chose, so check it before you use it as a path.
- **`stream()`** is the response's own stream with the shipped adapter and any other on `fetch`. With an adapter that has no `body` it is the stream of the `Blob`, so the file is in memory after all.
- **`blob()`** is a `File` with the server's file name when the response names one and the platform has `File`; its `type` is the content type.
- **`size`** is what `Content-Length` says, and `undefined` when the response has a `Content-Encoding`: the header then counts the compressed bytes, not the file's. A response sent in chunks has no length either. A cross-origin frontend sees `Content-Encoding` only if the backend exposes it (`WithExposedHeaders`); without that, the `size` of a compressed download is the compressed length.
- **Aborting** with `options.signal` also ends a download that is being read.
- **A download you never read** keeps its connection until the response is garbage-collected; call `stream().cancel()` to let go of it at once.

Content types come from `[ProducesResponseType(…, "image/png")]` or `[Produces("text/csv")]`; otherwise a file is `application/octet-stream`. A `byte[]` body stays JSON: System.Text.Json writes it as a Base64 string, which is a `string` in TypeScript and a `byte[]` in .NET. A `byte[]` form field is sent as its Base64 text, which form binding reads.

**A file from an action that does not say so** (`IActionResult Export() => File(bytes, "application/pdf", "a.pdf")`, warning `SW2006`) arrives as well: such an action's body is handed out untyped, and a body that is neither JSON nor text is the same `FileResponse`, as `unknown` in TypeScript and `object` in .NET ([A body nobody declares](responses.md#a-body-nobody-declares)). Check for it with `isFileResponse(body)` of the TypeScript runtime, which a parsed JSON object with a `fileName` does not pass ([A body nobody declares](responses.md#a-body-nobody-declares) has the example), and with `Value is FileResponse file` in .NET, where you dispose it. For the typed form, return a file result type (`FileContentResult`, `FileStreamResult`, `TypedResults.File`) or declare it: `[ProducesResponseType(typeof(FileContentResult), 200, "application/pdf")]`.

**Cross-origin frontends** can read the file name only if the backend exposes the header: `policy.WithExposedHeaders("Content-Disposition")`. Without it, `fileName` is `undefined`.

## File uploads

An action that binds form data sends `multipart/form-data`, with or without files:
- `IFormFile` (one file);
- `IFormFileCollection` or a collection of `IFormFile` (several files);
- `[FromForm]` values;
- a DTO under `[FromForm]` or with `IFormFile` members, whose members become the form fields;
- `IFormCollection` (the whole form).

One exception: when no member of the generated form record has a value to send, the .NET client sends an empty `application/x-www-form-urlencoded` body instead, because ASP.NET Core refuses the multipart body that .NET writes for a form without a part. The TypeScript, Vue and React clients send the empty `FormData`, which ASP.NET Core reads.

The client method takes one `form` argument in the place of a body:

| Target | Form | Files |
|---|---|---|
| TypeScript, Vue, React | An object with one member per form key, e.g. `{ file: Blob; title?: string \| null; tags?: string[] }`. The whole form (`IFormCollection`) is a `FormData`. | `Blob`; a `File` keeps its name. Several files are `Blob[]`. |
| .NET | A generated record `<Resource><Action>Form`, with required members first and optional ones defaulting to `null`. The whole form is a `MultipartFormDataContent`. | `FileUpload(Stream Content, string FileName, string? ContentType = null)`; several files are `IReadOnlyList<FileUpload>`. The caller owns the stream. |

On a controller without `[ApiController]`, an object parameter that names no source is sent as form fields as well, on `POST`, `PUT` and `PATCH`, unless a `[FromBody]` parameter stands next to it. Its method takes the object itself, not a `form`, and sends no body when the object has no value to send. Next to a file the method takes both, and sends them as one form ([Where a parameter is read from](routes-and-url-values.md#where-a-parameter-is-read-from)). An object with a file among its own members (`IFormFile` or a collection of them) is passed as a `form` instead, like the ones in the table.

<!-- snippet: tests/SignWeave.Docs.Tests/Examples/typescript/files.ts#upload -->
```ts
export async function attach(attachments: AttachmentsClient, file: Blob, caption: string): Promise<Attachment> {
    // One `form` argument; the client sends it as multipart/form-data. A File keeps its name.
    const result = await attachments.upload({ file, caption });

    // 400: the backend refused the form; the body names the fields (ValidationProblemDetails).
    if (result.unexpected || result.status !== 200) throw new Error(`The upload was refused: HTTP ${result.status}`);
    return result.body;
}
```

<!-- snippet: tests/SignWeave.Docs.Tests/Examples/dotnet/QueryAndFiles.cs#upload -->
```csharp
public static async Task<Attachment> AttachAsync(INotebookClient client, string path, string caption)
{
    await using var content = File.OpenRead(path);          // the caller owns the stream
    var form = new AttachmentsUploadForm(new FileUpload(content, Path.GetFileName(path), "text/plain"), Caption: caption);

    return await client.Rest.Attachments.UploadAsync(form) is AttachmentsUploadResult.Ok ok    // sent as multipart/form-data
        ? ok.Value
        : throw new InvalidOperationException("The upload was refused.");    // 400: the body names the fields
}
```

- **Field names** are what MVC binds: an explicit `[FromForm(Name = …)]`, else the parameter name, else the camel-cased member name of a DTO. MVC matches form keys case-insensitively.
- **The prefix of a DTO.** MVC reads a DTO without a prefix, unless one key of the form is the parameter's name or starts with it (`filter`, `filter.min`, `filter[0]`). Then it reads every member behind that name, and none without. So for `[FromForm] Report filter` with a member `Filter`, the client sends `filter.filter.min=5&filter.year=2024` (#294). A parameter with an explicit name (`[FromForm(Name = "p")]`, `[Bind(Prefix = "p")]`) is always read behind that name: `p.year=2024`. The field names of the form type stay as they are; only the keys on the wire change.
  - **No prefix** for an empty explicit name (`[FromForm(Name = "")]`, `[Bind(Prefix = "")]`). MVC then reads the members without a prefix and does not fall back to the parameter's name.
  - **No prefix** for a type with a model binder of its own (`[ModelBinder(typeof(X))]` on the parameter or its type). The binder reads `v=3`, and `v.v=3` is a 400.
  - **No prefix** for a DTO whose only key is the parameter's name (`[FromForm] Single v` with one member `V`). A binder registered through a provider cannot be seen in the source. Such a binder reads `v=3` and refuses `v.v=3` with 400. Without one, MVC reads `v.v` and binds nothing from `v=3`, so the member arrives at its default. The client cannot tell which applies, so it keeps `v=3` and warns with `SW2025`. Rename the parameter or the member, or put `[ModelBinder(typeof(X))]` on the type or the parameter. *Known limit:* a provider's binder is not detected for a DTO with more keys.
  - A key counts only if it is the name or continues with `.` or `[`. A member `FilterMode` of a DTO named `filter` does not count.
- **Values** are sent as text: numbers and dates invariantly (dates as ISO 8601). Enums go by number from .NET, also inside an object of the form; a dictionary's keys and values go by name. From TypeScript they go by C# member name, or by number where the server writes the enum as one. MVC's default enum conversion binds an enum by its member name or its number, but not by its JSON wire name (a naming policy, `[JsonStringEnumMemberName]`, an `[EnumMember]` value). System.Text.Json ignores `[EnumMember]`, so no client holds that text (#311). An enum with a `[TypeConverter]` of its own is read only through that converter, which may read neither the name nor the number: it gets `SW2026`. An enum whose member names differ only in case goes by number from both clients (#311).
- **A member that is an object** is sent member by member, with keys behind the field's name: `in.X=7`, `in.Items=1&in.Items=2`, `in.Deep.Y=3` (#294). Its field has the object's type, and its members follow the rules of a [query object](routes-and-url-values.md#query-objects-fromquery-on-an-object). Before #294 it was left out with `SW2005`.
  - **A member's explicit name is its key:** `[FromForm(Name = "a")]`, `[ModelBinder(Name = "a")]` or `[BindProperty(Name = "a")]` gives `in.a`.
  - **An object without a setter** (`public Inner In { get; } = new();`) is sent as well: MVC fills it in place. A property that computes an object (`=> new()`) is no part of the form.
  - **An object that its initializer creates** (`= new()`) is required where its type has a member the server demands: `[Required]`, or a reference that may not be null and has no initializer. That also holds where the member's type admits null (`Inner? In = new()`). Without a key for that member the server refuses the request.
  - **A member whose type parses itself** (`TryParse`, `IParsable<T>`, a type converter) is sent as its text under its key, `in.S=1-2` (#315). In a type that only forms and queries use, it is an optional `string`; in .NET an init property. An object that only such members fill comes after the form's other fields in .NET, so a call written for an earlier version still compiles. Where the server demands the member, it is required. Where the same type is a JSON body or a response as well, the .NET client leaves it out with `SW2005`: its one record holds the object there.
  - **Left out with `SW2005`**, each member with its reason: a file inside the object (`IFormFile`, a list of them), because the client's type of the object has no file member; put the file on the DTO itself. A type with a model binder of its own (`[ModelBinder(typeof(X))]`), because only the binder knows which keys it reads. A class derived from a collection or a dictionary, or a `SortedDictionary<K, V>`, because the client's type holds it as an object; as a member of the DTO itself it is sent. An object without a constructor model binding can use. A member with `[FromQuery]` or `[FromHeader]`, which is read from there.
- **A class derived from a collection** (`Tags : List<string>`) is read by model binding as that collection, and none of its own members. As a `[FromForm]` parameter or a DTO member it is a list of its elements, sent as repeated fields (`tags=a&tags=b`, #302). One model binding cannot create or fill (no constructor without parameters, read-only) is left out with `SW2005`.
- **A member that is a collection of objects** or a struct can't travel in a flat form. It is left out with warning `SW2005`.
- **A member that is an object which contains itself** is sent without the member that leads back to its type: of `Node { Node? Next; int V }` in the field `node` the client sends `node.V=1`, and leaves out `Node.Next` with warning `SW2005`.
- **A type model binding reads from one text** (`IPAddress`, `Version`, `Uri`, `CultureInfo`, `char`, a type of your own with `TryParse`, `IParsable<T>` or a type converter) is one form field, a `string` the client sends as it is (#302). For a `Uri` the .NET client has a `Uri`. That holds for a `[FromForm]` parameter and for a direct member of the DTO. In an object inside the form, `IPAddress`, `Version`, `CultureInfo` and `char` are `unknown` / `object` instead, with warning `SW4002`, and are sent as their text as well. A framework enum (`DayOfWeek`) is `unknown` / `object`, with warning `SW4002`, and is sent as its text. Before #302 a `[FromForm] IPAddress` was split into fields of its members, and such a DTO member was left out with `SW2005`.

**Not covered yet:** upload progress, a raw request body (`body: Blob`) and resumable transfers (#185).
