# ADR 0026: Binary bodies: file downloads and multipart uploads

Date: 2026-10-01
Status: Accepted

Amends ADR 0021 (decision 9: file and form actions are generated, and `SW2002` and `SW2003` are retired). Decision 2 (the adapter contract: `HttpResponse` also has an optional `body` and a required `clone()`) and decision 3 (downloads in TypeScript) are amended by ADR 0034, decision 5 (an object inside a form) by ADR 0033.

## Context

The pipeline only knew JSON bodies. The TypeScript `HttpAdapter` carried `string` bodies, and both emitters parsed every body as JSON.

- **Downloads (#115).** An action that returns a file (`FileResult` and its MVC subclasses, `TypedResults.File`/`Stream`, a `Stream`) answers with a binary body and a non-JSON content type. Since 1.0.0-alpha.2 such actions were left out of the clients with warning `SW2002` (ADR 0021).
- **Uploads (#132).** An action that binds form data (`IFormFile`, `IFormFileCollection`, `[FromForm]`, a DTO with `IFormFile` members) expects `multipart/form-data`. Since 1.0.0-alpha.3 such actions were left out with warning `SW2003`.
- **Server-only parameters.** Every parameter whose type lived under `Microsoft.AspNetCore.*` was dropped as server-only. That is how form files used to vanish silently, and any future wire-carrying framework type would vanish the same way.

## Decision

1. **One binary kind in the IR.** A new `TypeRef`, `BinaryRef`, stands for a binary body wherever a type can stand: a response arm, including the arms of a multi-status union, and a form file field.
   - It is produced only in body positions, never for a DTO property.
   - A `byte[]` stays JSON: System.Text.Json writes it as a base64 string, and so does the server.
   - Content types from `[ProducesResponseType(…, "image/png")]` and `[Produces]` go into the existing `ContentType`. Otherwise a binary arm is `application/octet-stream`.
2. **The TypeScript adapter contract reads lazily (breaking).** `HttpResponse` becomes a structural subset of the fetch API's `Response`: `status`, `headers.get(name)`, `text()` and `blob()`.
   - The generated client reads each response exactly once, with the reader its arm needs.
   - A fetch-based adapter can return the `fetch` response as it is. `HttpRequest.body` accepts `string | FormData`.
   - We chose this over an additive `responseType` hint next to a `string | Blob` body. The hint would have kept existing adapters compiling, but every client would have needed two code paths and a runtime check for adapters that ignore the hint. Breaking changes are acceptable before beta.
3. **Downloads in TypeScript are a `Blob`.** When the response names a file (`Content-Disposition`), the `Blob` is a `File` that carries the name. The content type is the blob's `type`. A runtime helper (`readFile`) does this, so no new type names enter the schema.
4. **Downloads in .NET are a `FileResponse`.**
   - It exposes `Stream Content`, `ContentType`, `FileName` and `Length`, and is disposable.
   - The operation sends with `HttpCompletionOption.ResponseHeadersRead`, and the `FileResponse` owns the response: the caller disposes it.
   - In a multi-status union the arm is `Ok(FileResponse Value)`. The binary arm is matched before any other arm reads the body as text.
5. **Uploads take one form object** (#132).
   - TypeScript gets a `form` parameter with an inline type. Files are `Blob` (a `File` keeps its name), several files are `Blob[]`, and the fields of a `[FromForm]` DTO are flattened with MVC's field names.
   - .NET gets a generated `<Resource><Action>Form` record, with `FileUpload(Stream Content, string FileName, string? ContentType)` for files.
   - An action that binds the whole form (`IFormCollection`) takes the form as is: a `FormData` in TypeScript, a `MultipartFormDataContent` in .NET.
   - A DTO member that is an object or a collection of objects can't travel in a flat form (MVC would need `a.b` and `a[0].b` keys). It is left out of the form with warning `SW2005`. *(Changed by #294, see the addendum of 2026-12-03 of [ADR 0033](0033-request-and-response-shapes.md): an object is sent member by member, with keys such as `in.X`. A collection of objects is still left out with `SW2005`.)*
6. **Forms are always `multipart/form-data`,** with or without files. MVC binds `[FromForm]` from both encodings, so one code path is enough. Raw binary request bodies (`[FromBody] Stream`) stay out of scope: they need a custom input formatter on the server.
7. **Server-only parameters are an explicit list:** `HttpContext`, `HttpRequest`, `HttpResponse`, `ClaimsPrincipal`, `CancellationToken`, `[FromServices]`/`[FromKeyedServices]` parameters, and the form types modelled above. Any other framework type is an ordinary parameter. Without a client counterpart, it becomes the any-type with `SW4002` (ADR 0021).
8. **`SW2002` and `SW2003` are retired.** File and form actions are generated again, and the codes are never reused.

## Consequences

- **Every TypeScript adapter changes.** It returns an object with `status`, `headers`, `text()` and `blob()`; for a fetch adapter that is the response itself. Passing a `FormData` body, it must not set `Content-Type`, because the browser adds the boundary.
- **Downloads and uploads are generated on every target.** The Vue and React wrappers hold only the client, so a `Blob` never enters reactive state.
- **.NET callers dispose a `FileResponse`.** Until they do, the connection stays open.
- **`FileResponse`, `FileUpload` and `Blob` are reserved names** in the signatures where the generator uses them (#54).
