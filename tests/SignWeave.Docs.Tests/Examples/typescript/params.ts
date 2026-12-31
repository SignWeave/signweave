import type { NotesClient, NotesClientWithUrls } from "./generated/rest-client";
import type { Note } from "./generated/schema";
import { ok } from "./generated/runtime/http-adapter";

// docs:begin params
export async function copyTwice(notes: NotesClient, id: number, key: string, signal: AbortSignal): Promise<Note[]> {
    // POST /notes/7/copies?count=2 with the header Idempotency-Key. title is left out, so the
    // server uses its default.
    return ok(notes.copy(id, { count: 2, key }, { signal }));
}
// docs:end params

/** The URL of that call: the same arguments without the header values. */
export function copyTwiceUrl(notes: NotesClientWithUrls, id: number): string {
    return notes.copy.url(id, { count: 2 });
}
