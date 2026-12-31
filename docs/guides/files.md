[Documentation](../README.md) › Guides

# Upload and download a file

An action that binds form data becomes a method with one `form` argument, sent as `multipart/form-data`. An action that answers with a file returns a **file response**: the file's name, content type and size from the headers, and the body as a stream.

The backend of the examples:

<!-- snippet: tests/SignWeave.Docs.Tests/Backend/Notebook.cs#files-controller -->
```csharp
[ApiController, Route("attachments")]
public sealed class AttachmentsController(AttachmentStore attachments) : ControllerBase
{
    [HttpPost]
    public async Task<ActionResult<Attachment>> Upload(IFormFile file, [FromForm] string? caption)
    {
        using var content = new MemoryStream();
        await file.CopyToAsync(content);
        return attachments.Add(file.FileName, file.ContentType, content.ToArray(), caption);
    }

    [HttpGet("{id:int}")]
    public Results<FileContentHttpResult, NotFound> Download(int id)
        => attachments.Get(id) is { } found
            ? TypedResults.File(found.Content, found.ContentType, found.Attachment.FileName)
            : TypedResults.NotFound();

    [HttpGet("export")]
    public FileContentResult Export()
        => File(Encoding.UTF8.GetBytes(attachments.Csv()), "text/csv", "attachments.csv");
}
```

## Upload

**TypeScript, Vue, React.** The form is an object with one member per form field. A file is a `Blob`; a `File` keeps its name.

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

In a browser the file typically comes from an `<input type="file">`: `input.files?.[0]`.

**.NET.** The form is a generated record `<Controller><Action>Form`. A file is a `FileUpload` with a stream, a file name and optionally a content type.

The .NET examples of this page are from one file with these `using` lines, next to the implicit usings of an SDK project. The types of the backend are in `Notebook.Client.Contracts`, the clients and result records in `Notebook.Client.Rest`:

<!-- snippet: tests/SignWeave.Docs.Tests/Examples/dotnet/QueryAndFiles.cs#files-usings -->
```csharp
using Notebook.Client;
using Notebook.Client.Contracts;
using Notebook.Client.Rest;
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

## Download

**TypeScript, Vue, React.** The method resolves when the response's headers are in. Nothing of the body is read until you ask for it, and it can be read once.

<!-- snippet: tests/SignWeave.Docs.Tests/Examples/typescript/files.ts#download -->
```ts
export async function readExport(attachments: AttachmentsClient): Promise<{ name: string; text: string }> {
    const file = await ok(attachments.export());        // resolves when the headers are in
    const name = file.fileName ?? "export.csv";         // from Content-Disposition
    const blob = await file.blob();                     // reads the body; it can be read once
    return { name, text: await blob.text() };
}
```

- `fileName` is `undefined` when the response has no `Content-Disposition`. A page on another origin sees the header only if the backend exposes it (`WithExposedHeaders("Content-Disposition")`).
- `blob()` holds the whole file in memory. For a large file use `stream()`:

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

`Download` has two arms, so the file is the body of the 200 arm ([response arms](responses.md)).

- A failure while the body arrives (a broken connection, an abort) comes from `blob()` or from reading the stream, not from the method. Put those calls inside your `try` as well.
- A download you never read keeps its connection open until the response is collected; `stream().cancel()` lets go of it.

**A download link.** To let the browser download the file itself, use the operation's `url`. It gives the URL the call would request, with the base URL, and sends nothing ([The URL of an operation](../reference/typescript-client.md#the-url-of-an-operation)). The Vue sample links to its report like this, with `rest` of the provided client (`const { rest } = useSampleBackendClient()`):

<!-- snippet: samples/frontends/vue/src/views/Restaurants.vue#vue-download-link -->
```ts
// The URL of the report, for a plain link: the browser downloads it, and nothing is sent before.
const reportUrl = rest.files.report.url();
```

The template has `<a :href="reportUrl" download>`. A link sends no headers, so this only works for a file that needs no bearer token (a cookie does go along).

**.NET.** The method returns a `FileResponse` as soon as the headers are in. It owns the HTTP response, so dispose it.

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

The file name comes from the server. `Path.GetFileName` keeps a name like `../../x` from leaving the folder.

As the body of an arm:

<!-- snippet: tests/SignWeave.Docs.Tests/Examples/dotnet/QueryAndFiles.cs#download-arm -->
```csharp
public static async Task<bool> DownloadToAsync(INotebookClient client, int id, Stream target)
{
    if (await client.Rest.Attachments.DownloadAsync(id) is not AttachmentsDownloadResult.Ok found)
        return false;                                        // 404: no such attachment

    await using var file = found.Value;                      // FileResponse
    await file.Content.CopyToAsync(target);
    return true;
}
```

## See also

- [Files](../reference/files.md): which return types and parameters count as files and forms, the field names, and every member of `FileResponse`.
- Not there yet: upload progress and raw request bodies (#185).
