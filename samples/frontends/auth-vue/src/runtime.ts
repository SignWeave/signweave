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
                if (v !== undefined) params.set(k, v);
            }
            const qs = params.toString();
            if (qs) url = `${url}?${qs}`;
        }

        const auth = useAuthStore();
        const token = auth.getToken();

        const headers: Record<string, string> = { ...(req.headers ?? {}) };
        if (token) headers["Authorization"] = `Bearer ${token}`;

        const response = await fetch(url, {
            method: req.method,
            headers,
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
