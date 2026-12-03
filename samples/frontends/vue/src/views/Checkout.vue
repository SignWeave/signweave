<script setup lang="ts">
import { ref, computed, inject, watch, type Ref } from "vue";
import { useRouter } from "vue-router";
import { useOrdersClient } from "../generated/composables/useOrdersClient";
import { expectStatus } from "../generated/composables/useSampleBackendClient";
import { formatPrice } from "../utils/formatPrice";
import type { PlaceOrderRequest } from "../generated/schema";
import type { CartItem, RestaurantAddress } from "../state/cart";

const cart = inject<Ref<CartItem[]>>("cart")!;
const cartTotal = inject<Ref<number>>("cartTotal")!;
const clearCartFn = inject<() => void>("clearCart")!;
const updateCartQuantity = inject<(id: string, delta: number) => void>("updateCartQuantity")!;
const removeFromCartFn = inject<(id: string) => void>("removeFromCart")!;
const lastRestaurantAddress = inject<Ref<RestaurantAddress | null>>("lastRestaurantAddress")!;
const lastRestaurantId = inject<Ref<string | null>>("lastRestaurantId")!;
const lastError = inject<Ref<string | null>>("lastError")!;

const { client } = useOrdersClient();
const router = useRouter();

const paymentType = ref<"card" | "cash" | "wallet">("card");
const line1 = ref("");
const line2 = ref<string | null>(null);
const city = ref("");
const postalCode = ref("");
const brand = ref("Visa");
const last4 = ref("");
const provider = ref("PayPal");
const placing = ref(false);

// Reactive prefill: re-runs whenever lastRestaurantAddress changes.
// `immediate: true` populates the form on first render even if the user
// arrived directly at /checkout. Plain ref-init wouldn't update on later
// restaurant switches.
watch(lastRestaurantAddress, (addr) => {
    if (!addr) return;
    line1.value = addr.line1;
    line2.value = addr.line2 ?? null;
    city.value = addr.city;
    postalCode.value = addr.postalCode;
}, { immediate: true });

const canPlace = computed(() => {
    if (cart.value.length === 0) return false;
    if (!line1.value || !city.value || !postalCode.value) return false;
    if (paymentType.value === "card" && last4.value.length !== 4) return false;
    return true;
});

async function placeOrder(): Promise<void> {
    placing.value = true;
    try {
        let payment: PlaceOrderRequest["payment"];
        if (paymentType.value === "card") {
            payment = { type: "card", brand: brand.value, last4: last4.value };
        } else if (paymentType.value === "wallet") {
            payment = { type: "wallet", provider: provider.value };
        } else {
            payment = { type: "cash" };
        }

        const body: PlaceOrderRequest = {
            restaurantId: lastRestaurantId.value ?? "",
            items: cart.value.map((c) => ({ menuItemId: c.menuItemId, quantity: c.quantity })),
            deliveryAddress: {
                line1: line1.value,
                line2: line2.value || null,
                city: city.value,
                postalCode: postalCode.value,
                country: "DE",
            },
            payment,
        };

        // expectStatus(): the arms of the 200 and the 400; any other answer throws an ApiError.
        const result = await expectStatus(client.value.place(body), 200, 400);
        // 400: the backend refused the request; its ValidationProblemDetails names the fields.
        if (result.status === 400) throw new Error(result.body?.title ?? "HTTP 400");
        clearCartFn();
        await router.push(`/orders/${result.body.id}`);
    } catch (err) {
        lastError.value = `Order failed: ${String(err)}`;
        placing.value = false;
    }
}
</script>

<template>
    <h1>Checkout</h1>

    <div v-if="cart.length === 0" class="mt-16">
        <p class="muted">Your cart is empty. <RouterLink to="/" class="back-link">Browse restaurants</RouterLink></p>
    </div>
    <template v-else>
        <h2 class="mt-16">Cart</h2>
        <div class="cart-review">
            <div v-for="item in cart" :key="item.menuItemId" class="cart-row">
                <span class="cart-item-name">{{ item.nameSnapshot }}</span>
                <button class="qty-btn" @click="updateCartQuantity(item.menuItemId, -1)">−</button>
                <span>{{ item.quantity }}</span>
                <button class="qty-btn" @click="updateCartQuantity(item.menuItemId, 1)">+</button>
                <span>{{ formatPrice(item.unitPriceCents * item.quantity) }}</span>
                <button class="qty-btn btn-danger" @click="removeFromCartFn(item.menuItemId)">✕</button>
            </div>
        </div>

        <h2 class="mt-16">Delivery Address</h2>
        <div class="form-group">
            <label for="line1">Street address</label>
            <input id="line1" v-model="line1" type="text" required placeholder="Musterstraße 1" />
        </div>
        <div class="form-group">
            <label for="line2">Address line 2 (optional)</label>
            <input id="line2" v-model="line2" type="text" placeholder="Apt, floor…" />
        </div>
        <div class="form-group">
            <label for="city">City</label>
            <input id="city" v-model="city" type="text" required placeholder="Berlin" />
        </div>
        <div class="form-group">
            <label for="postalCode">Postal Code</label>
            <input id="postalCode" v-model="postalCode" type="text" required placeholder="10117" />
        </div>
        <div class="form-group">
            <label for="country">Country</label>
            <input id="country" type="text" value="DE" disabled />
        </div>

        <h2 class="mt-24 mb-16">Payment Method</h2>
        <div class="payment-tabs">
            <input id="pay-card" v-model="paymentType" type="radio" name="paymentType" value="card" />
            <label for="pay-card">Card</label>
            <input id="pay-cash" v-model="paymentType" type="radio" name="paymentType" value="cash" />
            <label for="pay-cash">Cash</label>
            <input id="pay-wallet" v-model="paymentType" type="radio" name="paymentType" value="wallet" />
            <label for="pay-wallet">Wallet</label>
        </div>

        <template v-if="paymentType === 'card'">
            <div class="form-group">
                <label for="brand">Brand</label>
                <select id="brand" v-model="brand">
                    <option value="Visa">Visa</option>
                    <option value="Mastercard">Mastercard</option>
                    <option value="Amex">Amex</option>
                </select>
            </div>
            <div class="form-group">
                <label for="last4">Last 4 digits</label>
                <input id="last4" v-model="last4" type="text" maxlength="4" pattern="[0-9]{4}" placeholder="4242" data-testid="card-last4" />
            </div>
        </template>
        <p v-else-if="paymentType === 'cash'" class="muted">Pay the driver when they arrive.</p>
        <template v-else-if="paymentType === 'wallet'">
            <div class="form-group">
                <label for="provider">Provider</label>
                <select id="provider" v-model="provider">
                    <option value="PayPal">PayPal</option>
                    <option value="Apple Pay">Apple Pay</option>
                    <option value="Google Pay">Google Pay</option>
                </select>
            </div>
        </template>

        <p class="mt-16" style="font-weight:600;font-size:16px;">Total: {{ formatPrice(cartTotal) }}</p>

        <button class="btn-primary mt-16" :disabled="!canPlace || placing" data-testid="place-order" @click="placeOrder">
            {{ placing ? "Placing…" : "Place Order" }}
        </button>
    </template>
</template>
