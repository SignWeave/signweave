export type ConnectionState = "connected" | "reconnecting" | "disconnected" | "inactive";

export interface CartItem {
    menuItemId: string;
    nameSnapshot: string;
    quantity: number;
    unitPriceCents: number;
}

export interface AppState {
    cart: CartItem[];
    connectionState: ConnectionState;
    lastError: string | null;
    /** Address of the last-viewed restaurant, prefill checkout. */
    lastRestaurantAddress: {
        line1: string;
        line2: string | null;
        city: string;
        postalCode: string;
        country: string;
    } | null;
    /** ID of the last-viewed restaurant, used for PlaceOrderRequest.restaurantId. */
    lastRestaurantId: string | null;
}

type Listener = (state: Readonly<AppState>) => void;
type Unsubscribe = () => void;

const listeners = new Set<Listener>();

const state: AppState = {
    cart: [],
    connectionState: "inactive",
    lastError: null,
    lastRestaurantAddress: null,
    lastRestaurantId: null,
};

function notify(): void {
    const snap = Object.freeze({ ...state, cart: [...state.cart] });
    for (const l of listeners) l(snap);
}

export function getState(): Readonly<AppState> {
    return Object.freeze({ ...state, cart: [...state.cart] });
}

export function subscribe(listener: Listener): Unsubscribe {
    listeners.add(listener);
    return () => listeners.delete(listener);
}

export function addToCart(item: Omit<CartItem, "quantity"> & { quantity?: number }): void {
    const qty = item.quantity ?? 1;
    const existing = state.cart.find((c) => c.menuItemId === item.menuItemId);
    if (existing) {
        existing.quantity += qty;
    } else {
        state.cart.push({ ...item, quantity: qty });
    }
    notify();
}

export function removeFromCart(menuItemId: string): void {
    const idx = state.cart.findIndex((c) => c.menuItemId === menuItemId);
    if (idx >= 0) state.cart.splice(idx, 1);
    notify();
}

export function updateCartQuantity(menuItemId: string, delta: number): void {
    const existing = state.cart.find((c) => c.menuItemId === menuItemId);
    if (!existing) return;
    existing.quantity += delta;
    if (existing.quantity <= 0) removeFromCart(menuItemId);
    else notify();
}

export function clearCart(): void {
    state.cart = [];
    notify();
}

export function setConnectionState(cs: ConnectionState): void {
    state.connectionState = cs;
    notify();
}

export function setError(message: string | null): void {
    state.lastError = message;
    notify();
}

export function setLastRestaurantAddress(address: AppState["lastRestaurantAddress"]): void {
    state.lastRestaurantAddress = address;
}

export function setLastRestaurantId(id: string): void {
    state.lastRestaurantId = id;
}
