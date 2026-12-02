import { useEffect, useState } from "react";
import { useParams, useNavigate } from "react-router";
import { HubConnectionState } from "@microsoft/signalr";
import { useOrderTrackingHub } from "../generated/hooks/useOrderTrackingHub";
import { useOrdersClient } from "../generated/hooks/useOrdersClient";
import { ok } from "../generated/hooks/useSampleBackendClient";
import { formatPrice } from "../utils/formatPrice";
import { useCart } from "../context/CartContext";
import type { Order as OrderType, OrderStatus, DriverLocation } from "../generated/schema";

const STATUSES: OrderStatus[] = [
    "placed",
    "accepted",
    "preparing",
    "outForDelivery",
    "delivered",
];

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

export default function Order() {
    const { id } = useParams<{ id: string }>();
    const ordersClient = useOrdersClient();
    // docs:begin react-hub
    // The connection of the provided client, shared by every page; it stays when the page unmounts.
    const { state, error, client } = useOrderTrackingHub({ autoConnect: true });
    // docs:end react-hub
    const { setConnectionState, setLastError } = useCart();

    const [order, setOrder] = useState<OrderType | null>(null);
    const [driverLocation, setDriverLocation] = useState<DriverLocation | null>(null);
    const [loading, setLoading] = useState(true);
    const navigate = useNavigate();

    // Sync hub state into CartContext so header dot updates
    useEffect(() => {
        setConnectionState(state);
    }, [state, setConnectionState]);

    // Sync hub error into CartContext
    useEffect(() => {
        if (error) setLastError(error);
    }, [error, setLastError]);

    // Load order details
    useEffect(() => {
        if (!id) return;
        ok(ordersClient.get(id))
            .then(setOrder)
            .finally(() => setLoading(false));
    }, [ordersClient, id]);

    // docs:begin react-hub-events
    // The client of the shared connection is there from the first render and keeps its identity.
    // Each handler is registered in an effect whose cleanup is the unsubscribe it returns; it
    // stays across reconnects and restarts.
    useEffect(() => {
        const unsubStatus = client.onOrderStatusChanged((_orderId, newStatus) => {
            setOrder(prev => (prev ? { ...prev, status: newStatus } : prev));
        });
        const unsubDriver = client.onDriverLocationUpdated((_orderId, location) => setDriverLocation(location));
        const unsubCancelled = client.onOrderCancelled(() => {
            setOrder(prev => (prev ? { ...prev, status: "cancelled" } : prev));
        });
        return () => {
            unsubStatus();
            unsubDriver();
            unsubCancelled();
        };
    }, [client]);

    // A call needs the connection up: the page asks for its order's events whenever it connects.
    useEffect(() => {
        if (state === HubConnectionState.Connected && id) void client.subscribeToOrder(id);
    }, [client, state, id]);
    // docs:end react-hub-events


    if (loading) {
        return (
            <main className="container">
                <p className="muted">Loading order…</p>
            </main>
        );
    }

    if (!order) {
        return (
            <main className="container">
                <p className="muted">Order not found.</p>
            </main>
        );
    }

    const isCancelled = order.status === "cancelled";
    const currentIdx = STATUSES.indexOf(order.status as OrderStatus);

    return (
        <main className="container">
            <a
                href="#"
                className="back-link"
                onClick={e => { e.preventDefault(); navigate("/orders"); }}
            >
                &larr; Back to orders
            </a>
            <h1>Order #{order.id.slice(0, 8)}</h1>
            <p className="mt-8">
                <span
                    className={`status-badge ${statusClass(order.status)}`}
                    data-testid="status-badge"
                >
                    {STATUS_LABEL[order.status] ?? order.status}
                </span>
            </p>

            {!isCancelled && (
                <div className="timeline mt-16">
                    {STATUSES.map((s, i) => {
                        const cls =
                            i < currentIdx ? "done" : i === currentIdx ? "active" : "";
                        return (
                            <div key={s} className={`timeline-step ${cls}`}>
                                {STATUS_LABEL[s]}
                            </div>
                        );
                    })}
                </div>
            )}

            {state === HubConnectionState.Connected && (
                <p className="caption muted mt-8">
                    Live updates active
                    {driverLocation && (
                        <> · Driver at {driverLocation.lat.toFixed(4)}, {driverLocation.lng.toFixed(4)}</>
                    )}
                </p>
            )}

            <h2 className="mt-24">Items</h2>
            <div className="mt-8">
                {order.items.map((item, idx) => (
                    <div key={idx} className="cart-row">
                        <span className="cart-item-name">{item.nameSnapshot}</span>
                        <span className="muted">×{item.quantity}</span>
                        <span>{formatPrice(item.unitPriceCents * item.quantity)}</span>
                    </div>
                ))}
                <div className="cart-row" style={{ fontWeight: 600 }}>
                    <span className="cart-item-name">Total</span>
                    <span>{formatPrice(order.totalCents)}</span>
                </div>
            </div>

            <h2 className="mt-24">Delivery address</h2>
            <p className="mt-8">
                {order.deliveryAddress.line1}
                {order.deliveryAddress.line2 && <>, {order.deliveryAddress.line2}</>}
                , {order.deliveryAddress.city} {order.deliveryAddress.postalCode}
            </p>
        </main>
    );
}
