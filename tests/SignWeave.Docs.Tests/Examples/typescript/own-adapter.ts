// docs:begin own-adapter
import type { HttpAdapter } from "./generated/runtime/http-adapter";

/** What the HTTP library of this example offers; yours will differ. */
export interface HttpLibrary {
    send(request: {
        method: string;
        url: string;
        params?: Record<string, string | readonly string[] | undefined>;
        headers?: Record<string, string>;
        data?: string | FormData;
        signal?: AbortSignal;
    }): Promise<{ status: number; headers: Record<string, string>; data: Blob }>;
}

export function createLibraryAdapter(http: HttpLibrary): HttpAdapter {
    return {
        async request(req) {
            const answer = await http.send({
                method: req.method,
                url: req.path,
                ...(req.query && { params: req.query }),               // a collection is repeated keys: ?tag=a&tag=b
                ...(req.headers && { headers: req.headers }),
                ...(req.body !== undefined && { data: req.body }),     // a FormData goes out without a Content-Type of yours
                ...(req.signal && { signal: req.signal }),
            });
            const blob = answer.data;
            return {
                status: answer.status,                                 // a 404 is a response, not an exception
                headers: { get: (name) => answer.headers[name.toLowerCase()] ?? null },
                text: () => blob.text(),
                blob: async () => blob,
            };
        },
    };
}
// docs:end own-adapter
