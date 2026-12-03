import { useEffect, useState } from "react";
import { useNavigate } from "react-router";
import { useOrdersClient } from "../generated/hooks/useOrdersClient";
import { expectStatus } from "../generated/hooks/useSampleBackendClient";
import { formatPrice } from "../utils/formatPrice";
import { useCart } from "../context/CartContext";
import type { Address, PaymentMethod } from "../generated/schema";

type PaymentType = "card" | "cash" | "wallet";

export default function Checkout() {
    const ordersClient = useOrdersClient();
    const { items, clearCart, setLastError, lastRestaurantId, lastRestaurantAddress } = useCart();
    const navigate = useNavigate();

    const [address, setAddress] = useState<Address>({
        line1: "",
        line2: null,
        city: "",
        postalCode: "",
        country: "DE",
    });

    useEffect(() => {
        if (lastRestaurantAddress) {
            setAddress({ ...lastRestaurantAddress });
        }
    }, [lastRestaurantAddress]);

    const [paymentType, setPaymentType] = useState<PaymentType>("card");
    const [cardBrand, setCardBrand] = useState("Visa");
    const [cardLast4, setCardLast4] = useState("");
    const [walletProvider, setWalletProvider] = useState("PayPal");
    const [submitting, setSubmitting] = useState(false);

    const total = items.reduce((s, i) => s + i.unitPriceCents * i.quantity, 0);

    function buildPayment(): PaymentMethod {
        if (paymentType === "card") return { type: "card", brand: cardBrand, last4: cardLast4 };
        if (paymentType === "wallet") return { type: "wallet", provider: walletProvider };
        return { type: "cash" };
    }

    async function handleSubmit(e: React.FormEvent) {
        e.preventDefault();
        if (!lastRestaurantId) {
            setLastError(new Error("No restaurant selected. Add an item from a restaurant first."));
            return;
        }
        setSubmitting(true);
        try {
            // expectStatus(): the arms of the 200 and the 400; any other answer throws an ApiError.
            const result = await expectStatus(ordersClient.place({
                restaurantId: lastRestaurantId,
                items: items.map(i => ({ menuItemId: i.menuItemId, quantity: i.quantity })),
                deliveryAddress: address,
                payment: buildPayment(),
            }), 200, 400);
            // 400: the backend refused the request; its ValidationProblemDetails names the fields.
            if (result.status === 400) throw new Error(result.body?.title ?? "HTTP 400");
            clearCart();
            navigate(`/orders/${result.body.id}`);
        } catch (err) {
            setLastError(err as Error);
        } finally {
            setSubmitting(false);
        }
    }

    if (items.length === 0) {
        return (
            <main className="container">
                <p className="muted">Your cart is empty.</p>
            </main>
        );
    }

    return (
        <main className="container">
            <h1>Checkout</h1>

            <div className="cart-review mt-16">
                {items.map(item => (
                    <div key={item.menuItemId} className="cart-row">
                        <span className="cart-item-name">{item.nameSnapshot}</span>
                        <span className="muted">×{item.quantity}</span>
                        <span>{formatPrice(item.unitPriceCents * item.quantity)}</span>
                    </div>
                ))}
                <div className="cart-row" style={{ fontWeight: 600 }}>
                    <span className="cart-item-name">Total</span>
                    <span>{formatPrice(total)}</span>
                </div>
            </div>

            <form onSubmit={handleSubmit}>
                <h2 className="mt-24 mb-16">Delivery address</h2>
                <div className="form-group">
                    <label>Line 1</label>
                    <input
                        required
                        value={address.line1}
                        onChange={e => setAddress({ ...address, line1: e.target.value })}
                    />
                </div>
                <div className="form-group">
                    <label>Line 2 (optional)</label>
                    <input
                        value={address.line2 ?? ""}
                        onChange={e => setAddress({ ...address, line2: e.target.value || null })}
                    />
                </div>
                <div className="form-group">
                    <label>City</label>
                    <input
                        required
                        value={address.city}
                        onChange={e => setAddress({ ...address, city: e.target.value })}
                    />
                </div>
                <div className="form-group">
                    <label>Postal code</label>
                    <input
                        required
                        value={address.postalCode}
                        onChange={e => setAddress({ ...address, postalCode: e.target.value })}
                    />
                </div>
                <div className="form-group">
                    <label>Country</label>
                    <input value={address.country} disabled />
                </div>

                <h2 className="mt-24 mb-16">Payment</h2>
                <div className="payment-tabs">
                    {(["card", "cash", "wallet"] as PaymentType[]).map(t => (
                        <span key={t}>
                            <input
                                type="radio"
                                id={`pay-${t}`}
                                name="paymentType"
                                value={t}
                                checked={paymentType === t}
                                onChange={() => setPaymentType(t)}
                            />
                            <label htmlFor={`pay-${t}`}>{t.charAt(0).toUpperCase() + t.slice(1)}</label>
                        </span>
                    ))}
                </div>

                {paymentType === "card" && (
                    <>
                        <div className="form-group">
                            <label htmlFor="brand">Brand</label>
                            <select id="brand" value={cardBrand} onChange={e => setCardBrand(e.target.value)}>
                                <option value="Visa">Visa</option>
                                <option value="Mastercard">Mastercard</option>
                                <option value="Amex">Amex</option>
                            </select>
                        </div>
                        <div className="form-group">
                            <label htmlFor="last4">Last 4 digits</label>
                            <input
                                id="last4"
                                value={cardLast4}
                                onChange={e => setCardLast4(e.target.value)}
                                maxLength={4}
                                pattern="[0-9]{4}"
                                required
                                data-testid="card-last4"
                            />
                        </div>
                    </>
                )}
                {paymentType === "cash" && (
                    <p className="muted">Pay the driver when they arrive.</p>
                )}
                {paymentType === "wallet" && (
                    <div className="form-group">
                        <label htmlFor="provider">Provider</label>
                        <select id="provider" value={walletProvider} onChange={e => setWalletProvider(e.target.value)}>
                            <option value="PayPal">PayPal</option>
                            <option value="Apple Pay">Apple Pay</option>
                            <option value="Google Pay">Google Pay</option>
                        </select>
                    </div>
                )}

                <button
                    type="submit"
                    className="btn-primary mt-24"
                    disabled={submitting}
                    data-testid="place-order"
                >
                    {submitting ? "Placing order…" : "Place Order"}
                </button>
            </form>
        </main>
    );
}
