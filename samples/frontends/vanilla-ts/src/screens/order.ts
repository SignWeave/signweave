import { HubConnectionBuilder, HubConnectionState } from "@microsoft/signalr";
import { createOrdersClient } from "../generated/rest-client";
import { createOrderTrackingHubClient } from "../generated/hub-client";
import { createHttpAdapter } from "../generated/runtime/http-client";
import { ok } from "../generated/runtime/http-adapter";
import { setConnectionState, setError } from "../store";
import { formatPrice } from "../utils/formatPrice";
import type { RouteParams } from "../router";
import type { Order, OrderStatus } from "../generated/schema";

const adapter = createHttpAdapter({ baseUrl: "/" });
const ordersClient = createOrdersClient(adapter);

// Cleanup handles for the active hub subscription. The router calls
// render() on every navigation, and render() calls cleanupAll() before
// re-binding — so a single shared set is all the lifecycle we need.
const cleanupHandles = new Set<() => void>();

function cleanupAll(): void {
    for (const fn of cleanupHandles) fn();
    cleanupHandles.clear();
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

const TIMELINE_STEPS: OrderStatus[] = ["placed", "accepted", "preparing", "outForDelivery", "delivered"];

export function render(el: HTMLElement, params: RouteParams): void {
    // Tear down any previous hub session
    cleanupAll();

    const id = params["id"];
    if (!id) {
        el.innerHTML = `<p class="muted">Invalid order ID.</p>`;
        return;
    }

    el.innerHTML = `
        <a href="#/orders" class="back-link">← My Orders</a>
        <div id="order-content"><p class="muted">Loading…</p></div>
    `;

    const content = el.querySelector<HTMLElement>("#order-content")!;

    ok(ordersClient.get(id)).then((order) => {
        renderOrder(content, order);
        startHub(id, content);
    }).catch((err: unknown) => {
        setError(`Failed to load order: ${String(err)}`);
        content.innerHTML = `<p class="muted">Could not load order.</p>`;
    });
}

function renderOrder(content: HTMLElement, order: Order): void {
    const shortId = order.id.slice(0, 8);
    const isCancellable = ["placed", "accepted", "preparing"].includes(order.status);
    const isOutForDelivery = order.status === "outForDelivery";
    const isCancelled = order.status === "cancelled";

    content.innerHTML = `
        <div style="display:flex;align-items:center;gap:12px;flex-wrap:wrap">
            <h1>Order #${shortId}</h1>
            <span class="status-badge ${statusClass(order.status)}" data-testid="status-badge">${statusLabel(order.status)}</span>
            <span style="margin-left:auto;font-weight:600">${formatPrice(order.totalCents)}</span>
        </div>

        <div class="timeline mt-24" id="status-timeline"></div>

        ${isOutForDelivery ? `<div id="driver-location" class="mt-16 muted">Waiting for driver location…</div>` : ""}

        ${isCancellable ? `
            <button class="btn-danger mt-16" id="cancel-btn">Cancel Order</button>
        ` : ""}

        <h2 class="mt-24">Items</h2>
        <div class="mt-8">
            ${order.items.map((i) => `
                <div class="menu-item-row">
                    <span>${i.nameSnapshot} × ${i.quantity}</span>
                    <span>${formatPrice(i.unitPriceCents * i.quantity)}</span>
                </div>
            `).join("")}
        </div>
    `;

    renderTimeline(content, order.status, isCancelled);

    const cancelBtn = content.querySelector<HTMLButtonElement>("#cancel-btn");
    if (cancelBtn) {
        cancelBtn.addEventListener("click", () => {
            const reason = window.prompt("Reason for cancellation:") ?? "Customer request";
            cancelBtn.disabled = true;
            // Any answer but the 200 rejects with an ApiError, whose message is "HTTP <status>".
            ok(ordersClient.cancel(order.id, { reason })).then((cancelled) => {
                renderOrder(content, cancelled);
            }).catch((err: unknown) => {
                setError(`Cancel failed: ${String(err)}`);
                cancelBtn.disabled = false;
            });
        });
    }
}

function renderTimeline(content: HTMLElement, status: OrderStatus, isCancelled: boolean): void {
    const container = content.querySelector<HTMLElement>("#status-timeline");
    if (!container) return;

    container.innerHTML = "";

    if (isCancelled) {
        const step = document.createElement("div");
        step.className = "timeline-step active status-cancelled";
        step.textContent = "Cancelled";
        container.appendChild(step);
        return;
    }

    const currentIdx = TIMELINE_STEPS.indexOf(status);
    for (let i = 0; i < TIMELINE_STEPS.length; i++) {
        const s = TIMELINE_STEPS[i]!;
        const step = document.createElement("div");
        const isDone = i < currentIdx;
        const isActive = i === currentIdx;
        step.className = "timeline-step" + (isActive ? " active" : isDone ? " done" : "");
        step.textContent = statusLabel(s);
        container.appendChild(step);
    }
}

function startHub(orderId: string, content: HTMLElement): void {
    const connection = new HubConnectionBuilder()
        .withUrl("/hubs/order-tracking")
        .withAutomaticReconnect()
        .build();

    const hubClient = createOrderTrackingHubClient(connection);

    const unsubStatus = hubClient.onOrderStatusChanged((changedOrderId, newStatus, _at) => {
        if (changedOrderId !== orderId) return;
        const badge = content.querySelector<HTMLElement>("[data-testid='status-badge']");
        if (badge) {
            badge.textContent = statusLabel(newStatus as OrderStatus);
            badge.className = `status-badge ${statusClass(newStatus as OrderStatus)}`;
        }
        renderTimeline(content, newStatus as OrderStatus, newStatus === "cancelled");

        // Show/hide cancel button
        const cancelBtn = content.querySelector<HTMLButtonElement>("#cancel-btn");
        const isCancellable = ["placed", "accepted", "preparing"].includes(newStatus);
        if (cancelBtn && !isCancellable) {
            cancelBtn.remove();
        }
    });

    const unsubDriver = hubClient.onDriverLocationUpdated((changedOrderId, location) => {
        if (changedOrderId !== orderId) return;
        const driverEl = content.querySelector<HTMLElement>("#driver-location");
        if (!driverEl) {
            // Add it if not present
            const badge = content.querySelector<HTMLElement>("[data-testid='status-badge']");
            if (badge) {
                const div = document.createElement("div");
                div.id = "driver-location";
                div.className = "mt-16 muted";
                badge.closest("div")?.insertAdjacentElement("afterend", div);
            }
        }
        const el = content.querySelector<HTMLElement>("#driver-location");
        if (el) {
            const ts = new Date().toLocaleTimeString();
            el.textContent = `Driver is at ${location.lat.toFixed(4)}, ${location.lng.toFixed(4)}, updated ${ts}`;
        }
    });

    const unsubCancelled = hubClient.onOrderCancelled((changedOrderId, reason, _at) => {
        if (changedOrderId !== orderId) return;
        const badge = content.querySelector<HTMLElement>("[data-testid='status-badge']");
        if (badge) {
            badge.textContent = statusLabel("cancelled");
            badge.className = `status-badge ${statusClass("cancelled")}`;
        }
        renderTimeline(content, "cancelled", true);
        const cancelBtn = content.querySelector<HTMLButtonElement>("#cancel-btn");
        if (cancelBtn) cancelBtn.remove();

        const reasonEl = document.createElement("p");
        reasonEl.className = "muted mt-8";
        reasonEl.textContent = `Reason: ${reason}`;
        const timeline = content.querySelector<HTMLElement>("#status-timeline");
        timeline?.insertAdjacentElement("afterend", reasonEl);
    });

    connection.onreconnecting(() => setConnectionState("reconnecting"));
    connection.onreconnected(() => setConnectionState("connected"));
    connection.onclose(() => setConnectionState("disconnected"));

    connection.start().then(() => {
        setConnectionState("connected");
        return hubClient.subscribeToOrder(orderId);
    }).catch((err: unknown) => {
        setError(`SignalR connection failed: ${String(err)}`);
        setConnectionState("disconnected");
    });

    // Register cleanup
    const cleanup = (): void => {
        unsubStatus();
        unsubDriver();
        unsubCancelled();
        if (connection.state !== HubConnectionState.Disconnected) {
            hubClient.unsubscribeFromOrder(orderId)
                .then(() => connection.stop())
                .catch(() => connection.stop());
        }
        setConnectionState("inactive");
        cleanupHandles.delete(cleanup);
    };

    cleanupHandles.add(cleanup);
}
