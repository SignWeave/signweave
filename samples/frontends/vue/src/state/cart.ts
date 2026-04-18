import { ref, computed } from "vue";
import { HubConnectionState } from "@microsoft/signalr";

export interface CartItem {
    menuItemId: string;
    nameSnapshot: string;
    quantity: number;
    unitPriceCents: number;
}

export interface RestaurantAddress {
    line1: string;
    line2: string | null;
    city: string;
    postalCode: string;
    country: string;
}

export const cart = ref<CartItem[]>([]);
export const connectionState = ref<HubConnectionState>(HubConnectionState.Disconnected);
export const connectionActive = ref(false);
export const lastError = ref<string | null>(null);
export const lastRestaurantAddress = ref<RestaurantAddress | null>(null);
export const lastRestaurantId = ref<string | null>(null);

export const cartTotal = computed(() =>
    cart.value.reduce((sum, item) => sum + item.unitPriceCents * item.quantity, 0),
);

export function addToCart(item: Omit<CartItem, "quantity"> & { quantity?: number }): void {
    const qty = item.quantity ?? 1;
    const existing = cart.value.find((c) => c.menuItemId === item.menuItemId);
    if (existing) {
        existing.quantity += qty;
    } else {
        cart.value.push({ ...item, quantity: qty });
    }
}

export function removeFromCart(menuItemId: string): void {
    const idx = cart.value.findIndex((c) => c.menuItemId === menuItemId);
    if (idx >= 0) cart.value.splice(idx, 1);
}

export function updateCartQuantity(menuItemId: string, delta: number): void {
    const existing = cart.value.find((c) => c.menuItemId === menuItemId);
    if (!existing) return;
    existing.quantity += delta;
    if (existing.quantity <= 0) removeFromCart(menuItemId);
}

export function clearCart(): void {
    cart.value = [];
}
