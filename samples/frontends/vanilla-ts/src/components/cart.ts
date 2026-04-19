import { subscribe, getState, type CartItem } from "../store";

function formatCents(cents: number): string {
    const euros = Math.floor(cents / 100);
    const c = Math.abs(cents % 100);
    return `€${euros}.${c.toString().padStart(2, "0")}`;
}

function totalCents(items: CartItem[]): number {
    return items.reduce((sum, i) => sum + i.unitPriceCents * i.quantity, 0);
}

function totalItems(items: CartItem[]): number {
    return items.reduce((sum, i) => sum + i.quantity, 0);
}

export function mountCartWidget(): void {
    let widgetEl: HTMLElement | null = null;

    function render(): void {
        const { cart } = getState();

        if (widgetEl) {
            widgetEl.remove();
            widgetEl = null;
        }

        if (cart.length === 0) return;

        const el = document.createElement("div");
        el.className = "cart-widget";

        const summary = document.createElement("span");
        summary.className = "cart-summary";
        const count = totalItems(cart);
        summary.innerHTML = `<span data-testid="cart-count">${count}</span> item${count !== 1 ? "s" : ""} &mdash; ${formatCents(totalCents(cart))}`;

        const btn = document.createElement("button");
        btn.textContent = "Checkout";
        btn.addEventListener("click", () => {
            location.hash = "#/checkout";
        });

        el.appendChild(summary);
        el.appendChild(btn);
        document.body.appendChild(el);
        widgetEl = el;
    }

    subscribe(render);
    render();
}
