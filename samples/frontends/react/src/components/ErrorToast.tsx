import { useCart } from "../context/CartContext";

export default function ErrorToast() {
    const { lastError, setLastError } = useCart();

    if (!lastError) return null;

    return (
        <div
            className="error-toast"
            role="alert"
            data-testid="error-toast"
            onClick={() => setLastError(null)}
        >
            {lastError.message}
        </div>
    );
}
