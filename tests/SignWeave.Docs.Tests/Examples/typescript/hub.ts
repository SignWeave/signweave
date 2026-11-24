// docs:begin hub
import { HubConnectionBuilder } from "@microsoft/signalr";
import { createNotesHubClient } from "./generated/hub-client";
import type { Note } from "./generated/schema";

export async function watchNotes(baseUrl: string, token: () => string, onChange: (note: Note) => void) {
    const connection = new HubConnectionBuilder()
        .withUrl(`${baseUrl}/hubs/notes`, { accessTokenFactory: token })     // the bearer token, asked for when connecting
        .withAutomaticReconnect()
        .build();
    const hub = createNotesHubClient(connection);

    const unsubscribe = hub.onNoteChanged(onChange);     // a typed event; subscribe before the connection starts
    await connection.start();
    const count = await hub.countNotes();                // a typed hub method

    return {
        count,
        async stop(): Promise<void> {
            unsubscribe();
            await connection.stop();
        },
    };
}
// docs:end hub
