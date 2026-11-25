import { createHttpAdapter } from "./generated-reporting/runtime/http-client";
import { createReportsClient } from "./generated-reporting/rest-client";
import type { NotesClient } from "./generated/rest-client";
import type { Note } from "./generated/schema";

// docs:begin arms
export async function findNote(notes: NotesClient, id: number): Promise<Note | undefined> {
    const result = await notes.get(id);

    if (result.unexpected) {
        // The catch-all arm: a status the operation does not declare, with the response's text.
        throw new Error(`GET /notes/${id} answered ${result.status}: ${result.body}`);
    }
    switch (result.status) {
        case 200:
            return result.body;                                 // Note
        case 404:
            console.warn(result.body?.title ?? "Not found");    // ProblemDetails, if the 404 has one
            return undefined;
        case 401:
            throw new Error("Sign in first.");
    }
}
// docs:end arms

// docs:begin validation
export async function addNote(notes: NotesClient, title: string): Promise<Note | string[]> {
    const result = await notes.create({ title, color: "yellow" });

    if (!result.unexpected && result.status === 201) return result.body;
    if (!result.unexpected && result.status === 400) {
        // HttpValidationProblemDetails: the messages per field.
        return result.body?.errors["title"] ?? ["The note was refused."];
    }
    throw new Error(`POST /notes answered ${result.status}`);
}
// docs:end validation

// docs:begin catch-all
export function describeUnexpected(result: { status: number; body: string; json?: unknown }): string {
    // `body` is always the response's text. `json` is there as well when the response said it
    // is JSON and the text parsed.
    const error = result.json as { message?: string } | undefined;
    return error?.message ?? `HTTP ${result.status}: ${result.body}`;
}
// docs:end catch-all

// docs:begin abort
export async function listWithTimeout(notes: NotesClient, milliseconds: number) {
    // The options of the call are the last parameter of every method.
    return notes.list({}, { signal: AbortSignal.timeout(milliseconds) });
}
// docs:end abort

// docs:begin global-arm
export async function reportTitle(baseUrl: string, id: number): Promise<string> {
    const reports = createReportsClient(createHttpAdapter({ baseUrl }));
    const result = await reports.get(id);

    if (result.unexpected) return `HTTP ${result.status}`;
    if (result.status === 500) {
        // The global arm: declared once for the whole API, typed with its body.
        return `Failed: ${result.body?.message ?? "no details"}`;
    }
    return result.body.title;                                   // Report
}
// docs:end global-arm

// docs:begin value-or-throw
/** A result of a generated method, as far as this helper looks at it. */
type AnyResult = { status: number; body?: unknown; unexpected?: boolean };

/** The arms of a result that have a 2xx status. */
type Success<R> = R extends { status: infer S extends number; unexpected?: false }
    ? (`${S}` extends `2${number}` ? R : never)
    : never;

/** The body of such an arm; undefined for an arm without one. */
type Value<A> = A extends unknown ? ("body" extends keyof A ? A["body"] : undefined) : never;

/** Thrown for every arm that is not a 2xx arm; `result` is that arm. */
export class ResultError extends Error {
    readonly result: AnyResult;

    constructor(result: AnyResult) {
        super(`HTTP ${result.status}`);
        this.name = "ResultError";
        this.result = result;
    }
}

/** The body of the 2xx arm, or a ResultError for any other arm. */
export async function valueOrThrow<R extends AnyResult>(call: Promise<R>): Promise<Value<Success<R>>> {
    const result = await call;
    if (result.unexpected || result.status < 200 || result.status > 299) throw new ResultError(result);
    return result.body as Value<Success<R>>;
}
// docs:end value-or-throw

// docs:begin value-or-throw-use
export async function noteTitle(notes: NotesClient, id: number): Promise<string> {
    const note = await valueOrThrow(notes.get(id));     // Note; a 404, a 401 or any other status throws
    return note.title;
}
// docs:end value-or-throw-use
