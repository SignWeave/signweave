<script setup lang="ts">
import { inject, computed, type Ref } from "vue";
import { useRouter } from "vue-router";
import type { CartItem } from "../state/cart";

const cart = inject<Ref<CartItem[]>>("cart")!;
const cartTotal = inject<Ref<number>>("cartTotal")!;
const router = useRouter();

const itemCount = computed(() => cart.value.reduce((s, i) => s + i.quantity, 0));

function formatCents(cents: number): string {
    const euros = Math.floor(cents / 100);
    const c = Math.abs(cents % 100);
    return `€${euros}.${c.toString().padStart(2, "0")}`;
}
</script>

<template>
    <div v-if="itemCount > 0" class="cart-widget">
        <span class="cart-summary">
            <span data-testid="cart-count">{{ itemCount }}</span> item{{ itemCount !== 1 ? "s" : "" }} · {{ formatCents(cartTotal) }}
        </span>
        <button @click="router.push('/checkout')">Checkout</button>
    </div>
</template>
