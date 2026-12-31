import { useEffect, useState } from "react";
import { useNavigate } from "react-router";
import { useRestaurantsClient } from "../generated/hooks/useRestaurantsClient";
import { ok } from "../generated/hooks/useSampleBackendClient";
import type { RestaurantSummary } from "../generated/schema";

export default function Restaurants() {
    // docs:begin react-call
    const client = useRestaurantsClient();
    const [restaurants, setRestaurants] = useState<RestaurantSummary[]>([]);
    const [loading, setLoading] = useState(true);
    const navigate = useNavigate();

    useEffect(() => {
        // ok(): the body of the 200, or an ApiError for any other answer.
        ok(client.list({ pageSize: 20 }))
            .then(p => setRestaurants(p.items))
            .finally(() => setLoading(false));
    }, [client]);
    // docs:end react-call

    if (loading) {
        return (
            <main className="container">
                <p className="muted">Loading restaurants…</p>
            </main>
        );
    }

    return (
        <main className="container">
            <h1>Restaurants</h1>
            <div className="restaurant-grid">
                {restaurants.map(r => (
                    <article
                        key={r.id}
                        className="card"
                        data-testid="restaurant-card"
                        data-restaurant-name={r.name}
                        onClick={() => navigate(`/restaurants/${r.id}`)}
                    >
                        <h2>{r.name}</h2>
                        <p className="caption mt-8">
                            {r.address.line1}, {r.address.city}
                        </p>
                    </article>
                ))}
            </div>
            {restaurants.length === 0 && (
                <p className="muted mt-16">No restaurants available.</p>
            )}
        </main>
    );
}
