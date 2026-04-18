import { createContext, useContext, useState, type ReactNode } from "react";
import { HubConnectionState } from "@microsoft/signalr";
import type { OrderItemDraft } from "../generated/schema";

export interface CartItem extends OrderItemDraft {
    nameSnapshot: string;
    unitPriceCents: number;
}

export interface CartContextValue {
    items: CartItem[];
    addToCart: (item: CartItem) => void;
    removeFromCart: (menuItemId: string) => void;
    clearCart: () => void;
    total: number;
    connectionState: HubConnectionState;
    setConnectionState: (state: HubConnectionState) => void;
    lastError: Error | null;
    setLastError: (err: Error | null) => void;
}

const CartContext = createContext<CartContextValue | null>(null);

export function CartProvider({ children }: { children: ReactNode }) {
    const [items, setItems] = useState<CartItem[]>([]);
    const [connectionState, setConnectionState] = useState<HubConnectionState>(
        HubConnectionState.Disconnected
    );
    const [lastError, setLastError] = useState<Error | null>(null);

    function addToCart(item: CartItem) {
        setItems(prev => {
            const existing = prev.find(i => i.menuItemId === item.menuItemId);
            if (existing) {
                return prev.map(i =>
                    i.menuItemId === item.menuItemId
                        ? { ...i, quantity: i.quantity + item.quantity }
                        : i
                );
            }
            return [...prev, item];
        });
    }

    function removeFromCart(menuItemId: string) {
        setItems(prev => {
            const existing = prev.find(i => i.menuItemId === menuItemId);
            if (!existing) return prev;
            if (existing.quantity > 1) {
                return prev.map(i =>
                    i.menuItemId === menuItemId ? { ...i, quantity: i.quantity - 1 } : i
                );
            }
            return prev.filter(i => i.menuItemId !== menuItemId);
        });
    }

    function clearCart() {
        setItems([]);
    }

    const total = items.reduce((sum, i) => sum + i.unitPriceCents * i.quantity, 0);

    return (
        <CartContext.Provider
            value={{
                items,
                addToCart,
                removeFromCart,
                clearCart,
                total,
                connectionState,
                setConnectionState,
                lastError,
                setLastError,
            }}
        >
            {children}
        </CartContext.Provider>
    );
}

export function useCart(): CartContextValue {
    const ctx = useContext(CartContext);
    if (!ctx) throw new Error("useCart must be used within a CartProvider");
    return ctx;
}
