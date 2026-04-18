export type RouteParams = Record<string, string>;

export interface Route {
    path: string;
    render: (el: HTMLElement, params: RouteParams) => void;
}

function matchRoute(
    pattern: string,
    actual: string,
): RouteParams | null {
    const patternParts = pattern.split("/").filter(Boolean);
    const actualParts = actual.split("/").filter(Boolean);

    if (patternParts.length !== actualParts.length) return null;

    const params: RouteParams = {};
    for (let i = 0; i < patternParts.length; i++) {
        const p = patternParts[i]!;
        const a = actualParts[i]!;
        if (p.startsWith(":")) {
            params[p.slice(1)] = a;
        } else if (p !== a) {
            return null;
        }
    }
    return params;
}

function getPath(): string {
    const hash = location.hash.slice(1) || "/";
    return hash.split("?")[0] ?? "/";
}

export function startRouter(target: HTMLElement, routes: Route[]): void {
    function navigate(): void {
        const path = getPath();

        for (const route of routes) {
            const params = matchRoute(route.path, path);
            if (params !== null) {
                target.innerHTML = "";
                route.render(target, params);
                return;
            }
        }

        // 404 fallback
        target.innerHTML = `<div class="container"><h1>404</h1><p>Page not found.</p><a href="#/" class="back-link">← Home</a></div>`;
    }

    window.addEventListener("hashchange", navigate);
    navigate();
}
