import { createRestaurantsClient } from "../generated/rest-client";
import { createHttpAdapter } from "../generated/runtime/http-client";
import { ok } from "../generated/runtime/http-adapter";
import { setError } from "../store";
import type { RouteParams } from "../router";

const adapter = createHttpAdapter({ baseUrl: "/" });
const client = createRestaurantsClient(adapter);

export function render(el: HTMLElement, _params: RouteParams): void {
    el.innerHTML = `
        <h1>Restaurants</h1>
        <div class="restaurant-grid" id="restaurant-grid">
            <p class="muted">Loading…</p>
        </div>
    `;

    const grid = el.querySelector<HTMLElement>("#restaurant-grid")!;

    ok(client.list({ pageSize: 10 })).then((page) => {
        if (page.items.length === 0) {
            grid.innerHTML = `<p class="muted">No restaurants found.</p>`;
            return;
        }

        grid.innerHTML = "";
        for (const r of page.items) {
            const card = document.createElement("div");
            card.className = "card";
            card.setAttribute("data-testid", "restaurant-card");
            card.setAttribute("data-restaurant-name", r.name);
            card.innerHTML = `
                <h2>${escHtml(r.name)}</h2>
                <p class="caption muted">${escHtml(formatAddress(r.address))}</p>
            `;
            card.addEventListener("click", () => {
                location.hash = `#/restaurants/${r.id}`;
            });
            grid.appendChild(card);
        }

        if (page.nextCursor) {
            console.log("[restaurants] nextCursor:", page.nextCursor, "(ignored in v1)");
        }
    }).catch((err: unknown) => {
        setError(`Failed to load restaurants: ${String(err)}`);
        grid.innerHTML = `<p class="muted">Could not load restaurants.</p>`;
    });
}

function formatAddress(a: { line1: string; line2: string | null; city: string; postalCode: string; country: string }): string {
    const parts = [a.line1];
    if (a.line2) parts.push(a.line2);
    parts.push(`${a.postalCode} ${a.city}`);
    return parts.join(", ");
}

function escHtml(s: string): string {
    return s.replace(/&/g, "&amp;").replace(/</g, "&lt;").replace(/>/g, "&gt;").replace(/"/g, "&quot;");
}
