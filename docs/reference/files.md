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
    await using var file = await client.Rest.Attachments.ExportAsync();    // a FileResponse owns the response: dispose it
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

An action that binds form data sends `multipart/form-data`, always, with or without files:
- `IFormFile` (one file);
- `IFormFileCollection` or a collection of `IFormFile` (several files);
- `[FromForm]` values;
- a DTO under `[FromForm]` or with `IFormFile` members, whose members become the form fields;
- `IFormCollection` (the whole form).

The client method takes one `form` argument in the place of a body:

| Target | Form | Files |
|---|---|---|
| TypeScript, Vue, React | An object with one member per form key, e.g. `{ file: Blob; title?: string \| null; tags?: string[] }`. The whole form (`IFormCollection`) is a `FormData`. | `Blob`; a `File` keeps its name. Several files are `Blob[]`. |
| .NET | A generated record `<Resource><Action>Form`, with required members first and optional ones defaulting to `null`. The whole form is a `MultipartFormDataContent`. | `FileUpload(Stream Content, string FileName, string? ContentType = null)`; several files are `IReadOnlyList<FileUpload>`. The caller owns the stream. |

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

- **Field names** are what MVC binds: an explicit `[FromForm(Name = …)]`, else the parameter name, else the camel-cased member name of a DTO. MVC matches form keys case-insensitively, and a DTO binds without a prefix.
- **Values** are sent as text: numbers and dates invariantly (dates as ISO 8601), enums by number from .NET, and from TypeScript by C# member name, or by number where the server writes the enum as one. MVC binds an enum by its member name or its number, but not by its JSON wire name (a naming policy, `[JsonStringEnumMemberName]`).
- **A class derived from a collection** (`Tags : List<string>`) is read by model binding as that collection, and none of its own members. As a `[FromForm]` parameter or a DTO member it is a list of its elements, sent as repeated fields (`tags=a&tags=b`, #302). One model binding cannot create or fill (no constructor without parameters, read-only) is left out with `SW2005`.
- **A member that is an object or a collection of objects** can't travel in a flat form. It is left out with warning `SW2005`.
- **A type model binding reads from one text** (`IPAddress`, `Version`, `Uri`, `CultureInfo`, `char`, a type of your own with `TryParse`, `IParsable<T>` or a type converter) is one form field, a `string` the client sends as it is (#302). That holds for a `[FromForm]` parameter and for a DTO member. A framework enum (`DayOfWeek`) is `unknown` / `object`, with warning `SW4002`, and is sent as its text. Before #302 a `[FromForm] IPAddress` was split into fields of its members, and such a DTO member was left out with `SW2005`.

**Not covered yet:** upload progress, a raw request body (`body: Blob`) and resumable transfers (#185).
