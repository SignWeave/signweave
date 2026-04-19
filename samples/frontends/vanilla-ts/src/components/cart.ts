import { subscribe, getState, type CartItem } from "../store";
import { formatPrice } from "../utils/formatPrice";

function totalCents(items: CartItem[]): number {
    return items.reduce((sum, i) => sum + i.unitPriceCents * i.quantity, 0);
}

function totalItems(items: CartItem[]): number {
    return items.reduce((sum, i) => sum + i.quantity, 0);
}

let unsubscribeStore: (() => void) | null = null;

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
        summary.innerHTML = `<span data-testid="cart-count">${count}</span> item${count !== 1 ? "s" : ""} &mdash; ${formatPrice(totalCents(cart))}`;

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

    // Replace any prior subscription before re-mounting (HMR / re-init safety).
    unsubscribeStore?.();
    unsubscribeStore = subscribe(render);
    render();
}

export function unmountCartWidget(): void {
    unsubscribeStore?.();
    unsubscribeStore = null;
}
