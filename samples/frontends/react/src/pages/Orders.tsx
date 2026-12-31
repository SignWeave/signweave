import { useNavigate } from "react-router";
import { useMutation, useQuery, useQueryClient } from "@tanstack/react-query";
import { useSampleBackendQueries } from "../generated/client";
import { formatPrice } from "../utils/formatPrice";
import type { OrderStatus } from "../generated/schema";

const STATUS_LABEL: Record<OrderStatus, string> = {
    placed: "Placed",
    accepted: "Accepted",
    preparing: "Preparing",
    outForDelivery: "Out for Delivery",
    delivered: "Delivered",
    cancelled: "Cancelled",
};

function statusClass(s: OrderStatus): string {
    return `status-${s.toLowerCase().replace(/\s+/g, "")}`;
}

const isCancellable = (s: OrderStatus) => s === "placed" || s === "accepted" || s === "preparing";

// The orders page uses the TanStack Query building blocks (tanstackQuery: true): the list is a
// query, cancelling is a mutation, and a cancel marks the cached orders stale.
export default function Orders() {
    const navigate = useNavigate();
    // docs:begin react-query
    const q = useSampleBackendQueries();
    const queryClient = useQueryClient();

    const orders = useQuery(q.orders.queries.list({ pageSize: 20 }));

    const cancel = useMutation({
        ...q.orders.mutations.cancel(),
        // Every query of the orders controller is stale now: the list loads again.
        onSuccess: () => queryClient.invalidateQueries({ queryKey: q.orders.keys.all() }),
    });

    const cancelOrder = (id: string) => cancel.mutate({ id, body: { reason: "Customer request" } });
    // docs:end react-query

    if (orders.isPending) {
        return (
            <main className="container">
                <p className="muted">Loading orders…</p>
            </main>
        );
    }

    const items = orders.data?.items ?? [];
    return (
        <main className="container">
            <h1>My Orders</h1>
            <div className="mt-16">
                {orders.error && <p className="muted">Failed to load orders: {String(orders.error)}</p>}
                {cancel.error && <p className="muted">Cancel failed: {String(cancel.error)}</p>}
                {items.length === 0 && (
                    <p className="muted">No orders yet.</p>
                )}
                {items.map(order => (
                    <article
                        key={order.id}
                        className="card mb-16"
                        data-testid="order-row"
                        data-order-id={order.id}
                        onClick={() => navigate(`/orders/${order.id}`)}
                    >
                        <div style={{ display: "flex", justifyContent: "space-between", alignItems: "center" }}>
                            <span style={{ fontWeight: 600 }}>#{order.id.slice(0, 8)}</span>
                            <span
                                className={`status-badge ${statusClass(order.status)}`}
                                data-testid="status-badge"
                            >
                                {STATUS_LABEL[order.status] ?? order.status}
                            </span>
                        </div>
                        <p className="caption mt-8">
                            {new Date(order.placedAt).toLocaleDateString()} ·{" "}
                            {order.items.length} item{order.items.length !== 1 ? "s" : ""} ·{" "}
                            {formatPrice(order.totalCents)}
                        </p>
                        {isCancellable(order.status) && (
                            <button
                                className="btn-ghost"
                                data-testid="cancel-order"
                                disabled={cancel.isPending}
                                onClick={event => {
                                    event.stopPropagation();
                                    cancelOrder(order.id);
                                }}
                            >
                                Cancel
                            </button>
                        )}
                    </article>
                ))}
            </div>
        </main>
    );
}
