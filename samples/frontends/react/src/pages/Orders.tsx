import { useEffect, useState } from "react";
import { useNavigate } from "react-router-dom";
import { useOrdersClient } from "../generated/hooks/useOrdersClient";
import { fetchAdapter } from "../runtime";
import type { Order, OrderStatus } from "../generated/schema";

const STATUS_LABEL: Record<OrderStatus, string> = {
    placed: "Placed",
    accepted: "Accepted",
    preparing: "Preparing",
    outForDelivery: "Out for delivery",
    delivered: "Delivered",
    cancelled: "Cancelled",
};

function statusClass(s: OrderStatus): string {
    return `status-${s.toLowerCase().replace(/\s+/g, "")}`;
}

export default function Orders() {
    const client = useOrdersClient(fetchAdapter);
    const [orders, setOrders] = useState<Order[]>([]);
    const [loading, setLoading] = useState(true);
    const navigate = useNavigate();

    useEffect(() => {
        client
            .list(20)
            .then(p => setOrders(p.items))
            .finally(() => setLoading(false));
    }, [client]);

    const fmt = (cents: number) => {
        const euros = Math.floor(cents / 100);
        const c = cents % 100;
        return `€${euros}.${c.toString().padStart(2, "0")}`;
    };

    if (loading) {
        return (
            <main className="container">
                <p className="muted">Loading orders…</p>
            </main>
        );
    }

    return (
        <main className="container">
            <h1>Order History</h1>
            <div className="mt-16">
                {orders.length === 0 && (
                    <p className="muted">No orders yet.</p>
                )}
                {orders.map(order => (
                    <article
                        key={order.id}
                        className="card mb-16"
                        data-testid="order-row"
                        onClick={() => navigate(`/orders/${order.id}`)}
                    >
                        <div style={{ display: "flex", justifyContent: "space-between", alignItems: "center" }}>
                            <span style={{ fontWeight: 600 }}>#{order.id.slice(0, 8)}</span>
                            <span
                                className={`status-badge ${statusClass(order.status)}`}
                            >
                                {STATUS_LABEL[order.status] ?? order.status}
                            </span>
                        </div>
                        <p className="caption mt-8">
                            {new Date(order.placedAt).toLocaleDateString()} ·{" "}
                            {order.items.length} item{order.items.length !== 1 ? "s" : ""} ·{" "}
                            {fmt(order.totalCents)}
                        </p>
                    </article>
                ))}
            </div>
        </main>
    );
}
