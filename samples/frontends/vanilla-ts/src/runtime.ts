import type { HttpAdapter, HttpRequest, HttpResponse } from "./generated/runtime/http-adapter";

export function createFetchAdapter(baseUrl: string): HttpAdapter {
    return {
        async request(req: HttpRequest): Promise<HttpResponse> {
            let url = baseUrl.replace(/\/$/, "") + req.path;

            if (req.query) {
                const params = new URLSearchParams();
                for (const [k, v] of Object.entries(req.query)) {
                    if (v !== undefined) params.set(k, v);
                }
                const qs = params.toString();
                if (qs) url = `${url}?${qs}`;
            }

            const response = await fetch(url, {
                method: req.method,
                ...(req.headers !== undefined ? { headers: req.headers } : {}),
                ...(req.body !== undefined ? { body: req.body } : {}),
            });

            const body = await response.text();

            if (!response.ok) {
                throw new Error(
                    `HTTP ${response.status} ${response.statusText} — ${req.method} ${req.path}: ${body.slice(0, 200)}`,
                );
            }

            return { status: response.status, body };
        },
    };
}
