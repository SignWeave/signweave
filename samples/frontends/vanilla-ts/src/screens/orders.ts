import { createOrdersClient } from "../generated/rest-client";
import { createFetchAdapter } from "../runtime";
import { setError } from "../store";
import type { RouteParams } from "../router";
import type { Order, OrderStatus } from "../generated/schema";

const adapter = createFetchAdapter("/");
const client = createOrdersClient(adapter);

function formatCents(cents: number): string {
    const euros = Math.floor(cents / 100);
    const c = Math.abs(cents % 100);
    return `€${euros}.${c.toString().padStart(2, "0")}`;
}

function statusLabel(s: OrderStatus): string {
    const map: Record<OrderStatus, string> = {
        placed: "Placed",
        accepted: "Accepted",
        preparing: "Preparing",
        outForDelivery: "Out for Delivery",
        delivered: "Delivered",
        cancelled: "Cancelled",
    };
    return map[s] ?? s;
}

function statusClass(s: OrderStatus): string {
    const map: Record<OrderStatus, string> = {
        placed: "status-placed",
        accepted: "status-accepted",
        preparing: "status-preparing",
        outForDelivery: "status-outfordelivery",
        delivered: "status-delivered",
        cancelled: "status-cancelled",
    };
    return map[s] ?? "";
}

function renderRow(order: Order): HTMLElement {
    const row = document.createElement("div");
    row.className = "menu-item-row";
    row.style.cursor = "pointer";

    const info = document.createElement("div");
    info.className = "menu-item-info";

    const idSpan = document.createElement("span");
    idSpan.className = "menu-item-name";
    idSpan.textContent = `#${order.id.slice(0, 8)}`;

    const meta = document.createElement("p");
    meta.className = "caption muted";
    meta.textContent = new Date(order.placedAt).toLocaleString("de-DE");

    info.appendChild(idSpan);
    info.appendChild(meta);

    const actions = document.createElement("div");
    actions.className = "menu-item-actions";

    const badge = document.createElement("span");
    badge.className = `status-badge ${statusClass(order.status)}`;
    badge.setAttribute("data-testid", "status-badge");
    badge.textContent = statusLabel(order.status);

    const total = document.createElement("span");
    total.textContent = formatCents(order.totalCents);

    const viewBtn = document.createElement("button");
    viewBtn.className = "btn-ghost";
    viewBtn.textContent = "View";
    viewBtn.addEventListener("click", () => {
        location.hash = `#/orders/${order.id}`;
    });

    actions.appendChild(badge);
    actions.appendChild(total);
    actions.appendChild(viewBtn);

    row.appendChild(info);
    row.appendChild(actions);

    row.addEventListener("click", (e) => {
        if ((e.target as HTMLElement).tagName !== "BUTTON") {
            location.hash = `#/orders/${order.id}`;
        }
    });

    return row;
}

export function render(el: HTMLElement, _params: RouteParams): void {
    el.innerHTML = `
        <h1>My Orders</h1>
        <div id="orders-list" class="mt-16"><p class="muted">Loading…</p></div>
    `;

    const list = el.querySelector<HTMLElement>("#orders-list")!;

    client.list(10).then((page) => {
        if (page.items.length === 0) {
            list.innerHTML = `<p class="muted">No orders yet. <a href="#/" class="back-link">Order something!</a></p>`;
            return;
        }

        list.innerHTML = "";
        for (const order of page.items) {
            list.appendChild(renderRow(order));
        }

        if (page.nextCursor) {
            console.log("[orders] nextCursor:", page.nextCursor, "(ignored in v1)");
        }
    }).catch((err: unknown) => {
        setError(`Failed to load orders: ${String(err)}`);
        list.innerHTML = `<p class="muted">Could not load orders.</p>`;
    });
}
