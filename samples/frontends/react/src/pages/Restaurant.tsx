import { useEffect, useState } from "react";
import { useParams, useNavigate } from "react-router-dom";
import { useRestaurantsClient } from "../generated/hooks/useRestaurantsClient";
import { fetchAdapter } from "../runtime";
import { useCart } from "../context/CartContext";
import type { RestaurantDetails, MenuItem } from "../generated/schema";

export default function Restaurant() {
    const { id } = useParams<{ id: string }>();
    const client = useRestaurantsClient(fetchAdapter);
    const [restaurant, setRestaurant] = useState<RestaurantDetails | null>(null);
    const [loading, setLoading] = useState(true);
    const { addToCart, setLastRestaurant } = useCart();
    const navigate = useNavigate();

    useEffect(() => {
        if (!id) return;
        client
            .get(id)
            .then(r => {
                setRestaurant(r);
                setLastRestaurant(r.id, r.address);
            })
            .finally(() => setLoading(false));
    }, [client, id, setLastRestaurant]);

    const fmt = (cents: number) => {
        const euros = Math.floor(cents / 100);
        const c = cents % 100;
        return `€${euros}.${c.toString().padStart(2, "0")}`;
    };

    function handleAdd(item: MenuItem) {
        addToCart({
            menuItemId: item.id,
            quantity: 1,
            nameSnapshot: item.name,
            unitPriceCents: item.priceCents,
        });
    }

    if (loading) {
        return (
            <main className="container">
                <p className="muted">Loading…</p>
            </main>
        );
    }

    if (!restaurant) {
        return (
            <main className="container">
                <p className="muted">Restaurant not found.</p>
            </main>
        );
    }

    return (
        <main className="container">
            <a
                href="#"
                className="back-link"
                onClick={e => { e.preventDefault(); navigate("/"); }}
            >
                &larr; Back to restaurants
            </a>
            <h1 data-testid="restaurant-name">{restaurant.name}</h1>
            <p className="muted mt-8">
                {restaurant.address.line1}, {restaurant.address.city}
            </p>
            <h2 className="mt-24">Menu</h2>
            <div className="mt-16">
                {restaurant.menuItems.map(item => (
                    <div key={item.id} className="menu-item-row">
                        <div className="menu-item-info">
                            <div className="menu-item-name">{item.name}</div>
                            {item.description && (
                                <div className="menu-item-desc">{item.description}</div>
                            )}
                        </div>
                        <div className="menu-item-actions">
                            <span className="menu-item-price">{fmt(item.priceCents)}</span>
                            <button
                                className="btn-primary"
                                disabled={!item.isAvailable}
                                data-testid="add-menu-item"
                                onClick={() => handleAdd(item)}
                            >
                                Add
                            </button>
                        </div>
                    </div>
                ))}
            </div>
        </main>
    );
}
