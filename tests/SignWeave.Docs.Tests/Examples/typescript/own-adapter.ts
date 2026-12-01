// docs:begin own-adapter
import type { HttpAdapter, HttpResponse } from "./generated/runtime/http-adapter";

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
            const response = (): HttpResponse => ({
                status: answer.status,                                 // a 404 is a response, not an exception
                headers: { get: (name) => answer.headers[name.toLowerCase()] ?? null },
                text: () => blob.text(),
                blob: async () => blob,
                clone: response,                                       // a Blob can be read again, so a copy shares it
            });
            return response();
        },
    };
}
// docs:end own-adapter

// docs:begin clone-wrapper
/**
 * Wraps an adapter: reports the `code` of a 403's JSON body, and hands the response on with its
 * body unread, so the client still reads it as the 403 arm or the catch-all arm.
 */
export function reportingRefusals(inner: HttpAdapter, report: (code: string) => void): HttpAdapter {
    return {
        async request(req) {
            const response = await inner.request(req);
            if (response.status === 403) {
                try {
                    const body = JSON.parse(await response.clone().text()) as { code?: unknown };   // a copy: the original stays unread
                    if (typeof body.code === "string") report(body.code);
                } catch {
                    // Not JSON: nothing to report.
                }
            }
            return response;
        },
    };
}
// docs:end clone-wrapper

// docs:begin operation-wrapper
/**
 * Wraps an adapter: adds the bearer token to the requests of operations that are not anonymous.
 * Signing in and renewing the session go out without it.
 */
export function sendingTheToken(inner: HttpAdapter, token: () => string | undefined): HttpAdapter {
    return {
        request(req) {
            const value = token();
            if (req.operation.anonymous || value === undefined) return inner.request(req);
            return inner.request({ ...req, headers: { ...req.headers, Authorization: `Bearer ${value}` } });
        },
    };
}
// docs:end operation-wrapper
