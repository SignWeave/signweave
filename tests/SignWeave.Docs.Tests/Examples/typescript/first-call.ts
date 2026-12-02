// docs:begin first-call
import { createHttpAdapter } from "./generated/runtime/http-client";
import { ApiError, ok } from "./generated/runtime/http-adapter";
import { createStatusClient } from "./generated/rest-client";

export async function showStatus(baseUrl: string): Promise<string> {
    const adapter = createHttpAdapter({ baseUrl });
    const status = createStatusClient(adapter);

    try {
        const current = await ok(status.get());          // ServiceStatus, or an ApiError
        return `Version ${current.version}, ${current.notes} notes`;
    } catch (e) {
        if (e instanceof ApiError) return `The backend answered ${e.status}`;
        throw e;                                         // no response at all: the network, an abort
    }
}
// docs:end first-call
