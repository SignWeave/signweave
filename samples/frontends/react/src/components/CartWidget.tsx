import { useNavigate } from "react-router-dom";
import { useCart } from "../context/CartContext";
import { formatPrice } from "../utils/formatPrice";

export default function CartWidget() {
    const { items, total } = useCart();
    const navigate = useNavigate();

    const count = items.reduce((s, i) => s + i.quantity, 0);
    if (count === 0) return null;

    return (
        <div className="cart-widget" data-testid="cart-widget">
            <span className="cart-summary">
                <span data-testid="cart-count">{count}</span> item{count !== 1 ? "s" : ""} · {formatPrice(total)}
            </span>
            <button onClick={() => navigate("/checkout")}>Checkout</button>
        </div>
    );
}
