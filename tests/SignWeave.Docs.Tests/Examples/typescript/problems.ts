import { createHttpAdapter } from "./generated-lighthouse/runtime/http-client";
import { createLanternsClient } from "./generated-lighthouse/rest-client";

// docs:begin problem-kinds
export async function renameLantern(baseUrl: string, id: number, name: string): Promise<string> {
    const lanterns = createLanternsClient(createHttpAdapter({ baseUrl }));
    const result = await lanterns.rename(id, { name });

    // Also a problem without "$type", or with a value the key does not list.
    if (result.unexpected) return `HTTP ${result.status}`;
    if (result.status === 200) return result.body.name;               // Lantern
    if (result.kind === "ValidationProblemDetails") {
        // "$type": "validation": the messages per field.
        return Object.values(result.body.errors).flat().join(" ");
    }
    if (result.kind === "ProblemDetails") return result.body.title ?? "Refused";   // "$type": "problem"
    return "Refused";                                                    // a 400 without a body
}
// docs:end problem-kinds
