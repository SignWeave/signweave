import type { AttachmentsClient } from "./generated/rest-client";
import type { Attachment } from "./generated/schema";
import { isFileResponse, ok } from "./generated/runtime/http-adapter";

// docs:begin upload
export async function attach(attachments: AttachmentsClient, file: Blob, caption: string): Promise<Attachment> {
    // One `form` argument; the client sends it as multipart/form-data. A File keeps its name.
    const result = await attachments.upload({ file, caption });

    // 400: the backend refused the form; the body names the fields (ValidationProblemDetails).
    if (result.unexpected || result.status !== 200) throw new Error(`The upload was refused: HTTP ${result.status}`);
    return result.body;
}
// docs:end upload

// docs:begin download
export async function readExport(attachments: AttachmentsClient): Promise<{ name: string; text: string }> {
    const file = await ok(attachments.export());        // resolves when the headers are in
    const name = file.fileName ?? "export.csv";         // from Content-Disposition
    const blob = await file.blob();                     // reads the body; it can be read once
    return { name, text: await blob.text() };
}
// docs:end download

// docs:begin file-response
export async function describeExport(attachments: AttachmentsClient): Promise<string> {
    const file = await ok(attachments.export());
    const name = file.fileName;          // "attachments.csv", from Content-Disposition; undefined without one
    const type = file.contentType;       // "text/csv", or null
    const size = file.size;              // bytes, from Content-Length; undefined without one, or when compressed

    await file.stream().cancel();        // only the headers were wanted: this lets go of the connection
    return `${name} (${type}, ${size} bytes)`;
}
// docs:end file-response

// docs:begin download-stream
export async function downloadTo(attachments: AttachmentsClient, id: number, target: WritableStream<Uint8Array>): Promise<boolean> {
    const result = await attachments.download(id);
    if (result.unexpected || result.status !== 200) return false;      // 404: no such attachment

    // A large file, without holding it in memory.
    await result.body.stream().pipeTo(target);
    return true;
}
// docs:end download-stream

// docs:begin untyped-body
export async function describeBody(body: unknown): Promise<string> {
    // A file: the body of a file result, or a body nobody declares that is neither JSON nor text.
    // A parsed JSON object with a fileName is none.
    if (isFileResponse(body)) {
        await body.stream().cancel();                   // only the headers were wanted
        return `file ${body.fileName ?? "without a name"}`;
    }
    if (typeof body === "string") return `text of ${body.length} characters`;
    return body === undefined ? "no body" : `JSON ${JSON.stringify(body)}`;
}
// docs:end untyped-body
