import { HubConnectionState } from "@microsoft/signalr";
import { useCart } from "../context/CartContext";

const dotStyle: Record<HubConnectionState, string> = {
    [HubConnectionState.Connected]: "var(--dot-connected)",
    [HubConnectionState.Reconnecting]: "var(--dot-reconnecting)",
    [HubConnectionState.Disconnected]: "var(--dot-disconnected)",
    [HubConnectionState.Connecting]: "var(--dot-reconnecting)",
    [HubConnectionState.Disconnecting]: "var(--dot-disconnected)",
};

const dotTitle: Record<HubConnectionState, string> = {
    [HubConnectionState.Connected]: "Hub connected",
    [HubConnectionState.Reconnecting]: "Hub reconnecting…",
    [HubConnectionState.Disconnected]: "Hub disconnected",
    [HubConnectionState.Connecting]: "Hub connecting…",
    [HubConnectionState.Disconnecting]: "Hub disconnecting…",
};

export default function ConnectionDot() {
    const { connectionState } = useCart();
    return (
        <span
            className="connection-dot"
            data-testid="connection-dot"
            style={{ background: dotStyle[connectionState] ?? "var(--dot-inactive)" }}
            title={dotTitle[connectionState] ?? "Hub inactive"}
        />
    );
}
