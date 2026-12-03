import { createOrdersClient } from "../generated/rest-client";
import { createHttpAdapter } from "../generated/runtime/http-client";
import { expectStatus } from "../generated/runtime/http-adapter";
import { getState, updateCartQuantity, removeFromCart, clearCart, setError } from "../store";
import { formatPrice } from "../utils/formatPrice";
import type { RouteParams } from "../router";
import type { PlaceOrderRequest } from "../generated/schema";

const adapter = createHttpAdapter({ baseUrl: "/" });
const ordersClient = createOrdersClient(adapter);

function escHtml(s: string): string {
    return s.replace(/&/g, "&amp;").replace(/</g, "&lt;").replace(/>/g, "&gt;").replace(/"/g, "&quot;");
}

export function render(el: HTMLElement, _params: RouteParams): void {
    const state = getState();

    if (state.cart.length === 0) {
        el.innerHTML = `
            <h1>Checkout</h1>
            <p class="muted mt-16">Your cart is empty. <a href="#/" class="back-link">Browse restaurants</a></p>
        `;
        return;
    }

    const prefill = state.lastRestaurantAddress;

    el.innerHTML = `
        <h1>Checkout</h1>

        <h2 class="mt-16">Cart</h2>
        <div class="cart-review" id="cart-review"></div>

        <h2 class="mt-16">Delivery Address</h2>
        <form id="checkout-form">
            <div class="form-group">
                <label for="line1">Street address</label>
                <input type="text" id="line1" name="line1" required placeholder="Musterstraße 1" value="${escHtml(prefill?.line1 ?? "")}" />
            </div>
            <div class="form-group">
                <label for="line2">Address line 2 (optional)</label>
                <input type="text" id="line2" name="line2" placeholder="Apt, floor…" value="${escHtml(prefill?.line2 ?? "")}" />
            </div>
            <div class="form-group">
                <label for="city">City</label>
                <input type="text" id="city" name="city" required placeholder="Berlin" value="${escHtml(prefill?.city ?? "")}" />
            </div>
            <div class="form-group">
                <label for="postalCode">Postal Code</label>
                <input type="text" id="postalCode" name="postalCode" required placeholder="10117" value="${escHtml(prefill?.postalCode ?? "")}" />
            </div>
            <div class="form-group">
                <label for="country">Country</label>
                <input type="text" id="country" name="country" value="DE" disabled />
            </div>

            <h2 class="mt-24 mb-16">Payment Method</h2>
            <div class="payment-tabs">
                <input type="radio" id="pay-card" name="paymentType" value="card" checked />
                <label for="pay-card">Card</label>
                <input type="radio" id="pay-cash" name="paymentType" value="cash" />
                <label for="pay-cash">Cash</label>
                <input type="radio" id="pay-wallet" name="paymentType" value="wallet" />
                <label for="pay-wallet">Wallet</label>
            </div>

            <div id="payment-fields"></div>

            <p class="mt-16" id="total-line" style="font-weight:600;font-size:16px;"></p>

            <button type="submit" class="btn-primary mt-16" id="place-order-btn" data-testid="place-order">Place Order</button>
        </form>
    `;

    renderCartReview(el);
    updateTotalLine(el);
    renderPaymentFields(el, "card");

    // Payment type change
    const form = el.querySelector<HTMLFormElement>("#checkout-form")!;
    const radios = form.querySelectorAll<HTMLInputElement>("input[name='paymentType']");
    for (const radio of radios) {
        radio.addEventListener("change", () => {
            if (radio.checked) renderPaymentFields(el, radio.value);
        });
    }

    form.addEventListener("submit", (e) => {
        e.preventDefault();
        const btn = el.querySelector<HTMLButtonElement>("#place-order-btn")!;
        btn.disabled = true;
        btn.textContent = "Placing…";

        placeOrder(form).then((order) => {
            clearCart();
            location.hash = `#/orders/${order.id}`;
        }).catch((err: unknown) => {
            setError(`Order failed: ${String(err)}`);
            btn.disabled = false;
            btn.textContent = "Place Order";
        });
    });
}

function renderCartReview(el: HTMLElement): void {
    const container = el.querySelector<HTMLElement>("#cart-review")!;
    const { cart } = getState();

    container.innerHTML = "";
    for (const item of cart) {
        const row = document.createElement("div");
        row.className = "cart-row";

        const name = document.createElement("span");
        name.className = "cart-item-name";
        name.textContent = item.nameSnapshot;

        const minus = document.createElement("button");
        minus.className = "qty-btn";
        minus.textContent = "−";
        minus.addEventListener("click", () => {
            updateCartQuantity(item.menuItemId, -1);
            renderCartReview(el);
            updateTotalLine(el);
        });

        const qtySpan = document.createElement("span");
        qtySpan.textContent = `${item.quantity}`;

        const plus = document.createElement("button");
        plus.className = "qty-btn";
        plus.textContent = "+";
        plus.addEventListener("click", () => {
            updateCartQuantity(item.menuItemId, 1);
            renderCartReview(el);
            updateTotalLine(el);
        });

        const lineTotal = document.createElement("span");
        lineTotal.textContent = formatPrice(item.unitPriceCents * item.quantity);

        const trash = document.createElement("button");
        trash.className = "qty-btn btn-danger";
        trash.textContent = "✕";
        trash.addEventListener("click", () => {
            removeFromCart(item.menuItemId);
            renderCartReview(el);
            updateTotalLine(el);
        });

        row.appendChild(name);
        row.appendChild(minus);
        row.appendChild(qtySpan);
        row.appendChild(plus);
        row.appendChild(lineTotal);
        row.appendChild(trash);
        container.appendChild(row);
    }
}

function updateTotalLine(el: HTMLElement): void {
    const { cart } = getState();
    const total = cart.reduce((s, i) => s + i.unitPriceCents * i.quantity, 0);
    const totalEl = el.querySelector<HTMLElement>("#total-line");
    if (totalEl) totalEl.textContent = `Total: ${formatPrice(total)}`;
}

function renderPaymentFields(el: HTMLElement, payType: string): void {
    const container = el.querySelector<HTMLElement>("#payment-fields")!;
    container.innerHTML = "";

    if (payType === "card") {
        container.innerHTML = `
            <div class="form-group">
                <label for="brand">Brand</label>
                <select id="brand" name="brand">
                    <option value="Visa">Visa</option>
                    <option value="Mastercard">Mastercard</option>
                    <option value="Amex">Amex</option>
                </select>
            </div>
            <div class="form-group">
                <label for="last4">Last 4 digits</label>
                <input type="text" id="last4" name="last4" maxlength="4" pattern="[0-9]{4}" placeholder="4242" data-testid="card-last4" required />
            </div>
        `;
    } else if (payType === "cash") {
        const note = document.createElement("p");
        note.className = "muted";
        note.textContent = "Pay the driver when they arrive.";
        container.appendChild(note);
    } else if (payType === "wallet") {
        container.innerHTML = `
            <div class="form-group">
                <label for="provider">Provider</label>
                <select id="provider" name="provider">
                    <option value="PayPal">PayPal</option>
                    <option value="Apple Pay">Apple Pay</option>
                    <option value="Google Pay">Google Pay</option>
                </select>
            </div>
        `;
    }
}

async function placeOrder(form: HTMLFormElement): Promise<{ id: string }> {
    const data = new FormData(form);
    const { cart } = getState();

    const paymentType = (data.get("paymentType") as string | null) ?? "cash";
    let payment: PlaceOrderRequest["payment"];

    if (paymentType === "card") {
        payment = {
            type: "card",
            brand: (data.get("brand") as string | null) ?? "Visa",
            last4: (data.get("last4") as string | null) ?? "",
        };
    } else if (paymentType === "wallet") {
        payment = {
            type: "wallet",
            provider: (data.get("provider") as string | null) ?? "PayPal",
        };
    } else {
        payment = { type: "cash" };
    }

    const restaurantId = getState().lastRestaurantId ?? "";

    const body: PlaceOrderRequest = {
        restaurantId,
        items: cart.map((c) => ({ menuItemId: c.menuItemId, quantity: c.quantity })),
        deliveryAddress: {
            line1: (data.get("line1") as string | null) ?? "",
            line2: (data.get("line2") as string | null) || null,
            city: (data.get("city") as string | null) ?? "",
            postalCode: (data.get("postalCode") as string | null) ?? "",
            country: "DE",
        },
        payment,
    };

    // expectStatus(): the arms of the 200 and the 400; any other answer throws an ApiError.
    const result = await expectStatus(ordersClient.place(body), 200, 400);
    // 400: the backend refused the request; its ValidationProblemDetails names the fields.
    if (result.status === 400) throw new Error(result.body?.title ?? "HTTP 400");
    return result.body;
}
