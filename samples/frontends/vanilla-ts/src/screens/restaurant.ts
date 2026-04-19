import { createRestaurantsClient } from "../generated/rest-client";
import { createFetchAdapter } from "../runtime";
import { addToCart, getState, setError, setLastRestaurantAddress, setLastRestaurantId } from "../store";
import type { RouteParams } from "../router";
import type { MenuItem } from "../generated/schema";

const adapter = createFetchAdapter("/");
const client = createRestaurantsClient(adapter);

function formatCents(cents: number): string {
    const euros = Math.floor(cents / 100);
    const c = Math.abs(cents % 100);
    return `€${euros}.${c.toString().padStart(2, "0")}`;
}

function escHtml(s: string): string {
    return s.replace(/&/g, "&amp;").replace(/</g, "&lt;").replace(/>/g, "&gt;").replace(/"/g, "&quot;");
}

export function render(el: HTMLElement, params: RouteParams): void {
    const id = params["id"];
    if (!id) {
        el.innerHTML = `<p class="muted">Invalid restaurant ID.</p>`;
        return;
    }

    el.innerHTML = `
        <a href="#/" class="back-link">← Restaurants</a>
        <div id="restaurant-content"><p class="muted">Loading…</p></div>
    `;

    const content = el.querySelector<HTMLElement>("#restaurant-content")!;

    client.get(id).then((restaurant) => {
        // Save address and ID for checkout prefill
        setLastRestaurantAddress(restaurant.address);
        setLastRestaurantId(restaurant.id);

        content.innerHTML = `
            <h1>${escHtml(restaurant.name)}</h1>
            <p class="muted mt-8">📍 ${escHtml(formatAddress(restaurant.address))}</p>
            <h2 class="mt-24">Menu</h2>
            <div id="menu-items"></div>
        `;

        const menuContainer = content.querySelector<HTMLElement>("#menu-items")!;

        // Track per-item quantities from current cart state
        function getCartQty(menuItemId: string): number {
            return getState().cart.find((c) => c.menuItemId === menuItemId)?.quantity ?? 0;
        }

        function renderMenuItem(item: MenuItem): HTMLElement {
            const row = document.createElement("div");
            row.className = "menu-item-row";
            if (!item.isAvailable) row.style.opacity = "0.5";

            const info = document.createElement("div");
            info.className = "menu-item-info";

            const name = document.createElement("span");
            name.className = "menu-item-name";
            name.textContent = item.name;
            info.appendChild(name);

            if (item.description) {
                const desc = document.createElement("p");
                desc.className = "menu-item-desc";
                desc.textContent = item.description;
                info.appendChild(desc);
            }

            const actions = document.createElement("div");
            actions.className = "menu-item-actions";

            const price = document.createElement("span");
            price.className = "menu-item-price";
            price.textContent = formatCents(item.priceCents);

            if (!item.isAvailable) {
                const soldOut = document.createElement("span");
                soldOut.className = "muted caption";
                soldOut.textContent = "Sold out";
                actions.appendChild(price);
                actions.appendChild(soldOut);
            } else {
                const qty = getCartQty(item.id);
                const addBtn = document.createElement("button");
                addBtn.className = "btn-primary";
                addBtn.setAttribute("data-testid", "add-menu-item");
                addBtn.setAttribute("data-menu-item-id", item.id);
                addBtn.textContent = qty > 0 ? `Add (${qty})` : "Add";
                addBtn.addEventListener("click", () => {
                    addToCart({
                        menuItemId: item.id,
                        nameSnapshot: item.name,
                        unitPriceCents: item.priceCents,
                    });
                    const newQty = getCartQty(item.id);
                    addBtn.textContent = `Add (${newQty})`;
                });

                actions.appendChild(price);
                actions.appendChild(addBtn);
            }

            row.appendChild(info);
            row.appendChild(actions);
            return row;
        }

        for (const item of restaurant.menuItems) {
            menuContainer.appendChild(renderMenuItem(item));
        }
    }).catch((err: unknown) => {
        setError(`Failed to load restaurant: ${String(err)}`);
        content.innerHTML = `<p class="muted">Could not load restaurant details.</p>`;
    });
}

function formatAddress(a: { line1: string; line2: string | null; city: string; postalCode: string; country: string }): string {
    const parts = [a.line1];
    if (a.line2) parts.push(a.line2);
    parts.push(`${a.postalCode} ${a.city}`);
    return parts.join(", ");
}
