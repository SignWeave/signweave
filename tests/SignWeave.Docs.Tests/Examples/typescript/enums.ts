import { NoteColor } from "./generated/schema";

// docs:begin enum-values
// The values of a string enum at run time: its wire names, typed NoteColor.
export const colorOptions: NoteColor[] = Object.values(NoteColor);   // ["plain", "yellow", "red"]

export function isNoteColor(value: string): value is NoteColor {
    return (Object.values(NoteColor) as string[]).includes(value);
}

export const highlight: NoteColor = NoteColor.Yellow;                // "yellow"
// docs:end enum-values
