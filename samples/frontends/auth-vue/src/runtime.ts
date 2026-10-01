import type { HttpAdapter, HttpRequest, HttpResponse } from "./generated/runtime/http-adapter";
import { useAuthStore } from "./stores/auth";

/**
 * Adapter that injects a Bearer token from the pinia auth store on each request.
 * Created lazily so the adapter can be constructed before pinia is wired in tests.
 */
export const bearerAdapter: HttpAdapter = {
    async request(req: HttpRequest): Promise<HttpResponse> {
        let url = req.path;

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

        const auth = useAuthStore();
        const token = auth.getToken();

        const headers: Record<string, string> = { ...(req.headers ?? {}) };
        if (token) headers["Authorization"] = `Bearer ${token}`;

        // The fetch Response is the HttpResponse the client reads (ADR 0026).
        return fetch(url, {
            method: req.method,
            headers,
            ...(req.body !== undefined ? { body: req.body } : {}),
        });
    },
};
