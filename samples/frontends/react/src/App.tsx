import { Routes, Route, NavLink } from "react-router-dom";
import { CartProvider } from "./context/CartContext";
import CartWidget from "./components/CartWidget";
import ConnectionDot from "./components/ConnectionDot";
import ErrorToast from "./components/ErrorToast";
import Restaurants from "./pages/Restaurants";
import Restaurant from "./pages/Restaurant";
import Checkout from "./pages/Checkout";
import Order from "./pages/Order";
import Orders from "./pages/Orders";

export default function App() {
    return (
        <CartProvider>
            <header className="app-header">
                <div className="app-header-inner">
                    <NavLink to="/" className="app-name">SignWeave Delivery</NavLink>
                    <nav>
                        <NavLink to="/restaurants">Restaurants</NavLink>
                        <NavLink to="/orders">My Orders</NavLink>
                    </nav>
                    <ConnectionDot />
                </div>
            </header>
            <Routes>
                <Route path="/" element={<Restaurants />} />
                <Route path="/restaurants" element={<Restaurants />} />
                <Route path="/restaurants/:id" element={<Restaurant />} />
                <Route path="/checkout" element={<Checkout />} />
                <Route path="/orders" element={<Orders />} />
                <Route path="/orders/:id" element={<Order />} />
            </Routes>
            <CartWidget />
            <ErrorToast />
        </CartProvider>
    );
}
