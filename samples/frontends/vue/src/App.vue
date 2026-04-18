<script setup lang="ts">
import { provide } from "vue";
import { RouterView, RouterLink } from "vue-router";
import CartWidget from "./components/CartWidget.vue";
import ConnectionDot from "./components/ConnectionDot.vue";
import ErrorToast from "./components/ErrorToast.vue";
import {
    cart,
    cartTotal,
    connectionState,
    connectionActive,
    lastError,
    addToCart,
    removeFromCart,
    updateCartQuantity,
    clearCart,
    lastRestaurantAddress,
    lastRestaurantId,
} from "./state/cart";

// Provide cart state and helpers to all descendant components via inject()
provide("cart", cart);
provide("cartTotal", cartTotal);
provide("connectionState", connectionState);
provide("connectionActive", connectionActive);
provide("lastError", lastError);
provide("addToCart", addToCart);
provide("removeFromCart", removeFromCart);
provide("updateCartQuantity", updateCartQuantity);
provide("clearCart", clearCart);
provide("lastRestaurantAddress", lastRestaurantAddress);
provide("lastRestaurantId", lastRestaurantId);
</script>

<template>
    <header class="app-header">
        <div class="app-header-inner">
            <RouterLink to="/" class="app-name">SignWeave Delivery</RouterLink>
            <nav>
                <RouterLink to="/">Restaurants</RouterLink>
                <RouterLink to="/orders">My Orders</RouterLink>
            </nav>
            <ConnectionDot />
        </div>
    </header>

    <main class="container" style="padding-top: 24px">
        <RouterView />
    </main>

    <CartWidget />
    <ErrorToast />
</template>
