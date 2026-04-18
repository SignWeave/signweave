import { subscribe, getState, type ConnectionState } from "../store";

function dotColor(cs: ConnectionState): string {
    switch (cs) {
        case "connected":    return "var(--dot-connected)";
        case "reconnecting": return "var(--dot-reconnecting)";
        case "disconnected": return "var(--dot-disconnected)";
        default:             return "var(--dot-inactive)";
    }
}

export function createConnectionDot(): HTMLElement {
    const dot = document.createElement("span");
    dot.className = "connection-dot";
    dot.title = "Connection state";

    function update(): void {
        const { connectionState } = getState();
        dot.style.background = dotColor(connectionState);
        dot.title = connectionState;
    }

    update();
    const unsub = subscribe(update);
    // Allow caller to clean up by storing unsub on the element
    (dot as HTMLElement & { _unsub?: () => void })._unsub = unsub;

    return dot;
}
