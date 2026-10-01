import type { HttpAdapter, HttpRequest, HttpResponse } from "./generated/runtime/http-adapter";

export function createFetchAdapter(baseUrl: string): HttpAdapter {
    return {
        async request(req: HttpRequest): Promise<HttpResponse> {
            let url = baseUrl.replace(/\/$/, "") + req.path;

            if (req.query) {
                const params = new URLSearchParams();
                for (const [k, v] of Object.entries(req.query)) {
                    if (v === undefined) continue;
                    // A collection is sent as repeated keys (?tag=a&tag=b).
                    for (const value of typeof v === "string" ? [v] : v) params.append(k, value);
                }
                const qs = params.toString();
                if (qs) url = `${url}?${qs}`;
            }

            // The fetch Response is the HttpResponse the client reads (ADR 0026).
            return fetch(url, {
                method: req.method,
                ...(req.headers !== undefined ? { headers: req.headers } : {}),
                ...(req.body !== undefined ? { body: req.body } : {}),
            });
        },
    };
}
