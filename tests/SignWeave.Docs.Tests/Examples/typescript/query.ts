import type { NotesClient } from "./generated/rest-client";
import type { Note } from "./generated/schema";

// docs:begin query
export async function yellowNotes(notes: NotesClient, text: string): Promise<Note[]> {
    // GET /notes?Text=…&Color=Yellow&Tags=home&Tags=urgent&PageSize=50
    const result = await notes.list({ text, color: "yellow", tags: ["home", "urgent"], pageSize: 50 });

    if (result.unexpected || result.status !== 200) throw new Error(`HTTP ${result.status}`);
    return result.body.items;
}
// docs:end query
