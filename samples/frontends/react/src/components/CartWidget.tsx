import { useNavigate } from "react-router-dom";
import { useCart } from "../context/CartContext";

export default function CartWidget() {
    const { items, total } = useCart();
    const navigate = useNavigate();

    const count = items.reduce((s, i) => s + i.quantity, 0);
    if (count === 0) return null;

    const fmt = (cents: number) => `$${(cents / 100).toFixed(2)}`;

    return (
        <div className="cart-widget" data-testid="cart-widget">
            <span className="cart-summary">
                {count} item{count !== 1 ? "s" : ""} · {fmt(total)}
            </span>
            <button onClick={() => navigate("/checkout")}>Checkout</button>
        </div>
    );
}
