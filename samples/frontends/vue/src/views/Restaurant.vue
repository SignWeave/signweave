<script setup lang="ts">
import { ref, onMounted, inject, type Ref } from "vue";
import { useRestaurantsClient } from "../generated/composables/useRestaurantsClient";
import { fetchAdapter } from "../runtime";
import type { RestaurantDetails, MenuItem } from "../generated/schema";
import type { CartItem, RestaurantAddress } from "../state/cart";

const props = defineProps<{ id: string }>();

const lastError = inject<Ref<string | null>>("lastError")!;
const addToCartFn = inject<(item: Omit<CartItem, "quantity"> & { quantity?: number }) => void>("addToCart")!;
const cart = inject<Ref<CartItem[]>>("cart")!;
const lastRestaurantAddress = inject<Ref<RestaurantAddress | null>>("lastRestaurantAddress")!;
const lastRestaurantId = inject<Ref<string | null>>("lastRestaurantId")!;

const { client } = useRestaurantsClient({ adapter: fetchAdapter });

const restaurant = ref<RestaurantDetails | null>(null);
const loading = ref(true);

function formatCents(cents: number): string {
    const euros = Math.floor(cents / 100);
    const c = Math.abs(cents % 100);
    return `€${euros}.${c.toString().padStart(2, "0")}`;
}

function formatAddress(a: { line1: string; line2: string | null; city: string; postalCode: string; country: string }): string {
    const parts = [a.line1];
    if (a.line2) parts.push(a.line2);
    parts.push(`${a.postalCode} ${a.city}`);
    return parts.join(", ");
}

function getCartQty(menuItemId: string): number {
    return cart.value.find((c) => c.menuItemId === menuItemId)?.quantity ?? 0;
}

function handleAdd(item: MenuItem): void {
    addToCartFn({
        menuItemId: item.id,
        nameSnapshot: item.name,
        unitPriceCents: item.priceCents,
    });
}

onMounted(async () => {
    try {
        const r = await client.value.get(props.id);
        restaurant.value = r;
        lastRestaurantAddress.value = r.address;
        lastRestaurantId.value = r.id;
    } catch (err) {
        lastError.value = `Failed to load restaurant: ${String(err)}`;
    } finally {
        loading.value = false;
    }
});
</script>

<template>
    <RouterLink to="/" class="back-link">← Restaurants</RouterLink>

    <p v-if="loading" class="muted">Loading…</p>
    <p v-else-if="!restaurant" class="muted">Could not load restaurant details.</p>
    <template v-else>
        <h1>{{ restaurant.name }}</h1>
        <p class="muted mt-8">📍 {{ formatAddress(restaurant.address) }}</p>

        <h2 class="mt-24">Menu</h2>
        <div
            v-for="item in restaurant.menuItems"
            :key="item.id"
            class="menu-item-row"
            :style="!item.isAvailable ? { opacity: '0.5' } : {}"
        >
            <div class="menu-item-info">
                <span class="menu-item-name">{{ item.name }}</span>
                <p v-if="item.description" class="menu-item-desc">{{ item.description }}</p>
            </div>
            <div class="menu-item-actions">
                <span class="menu-item-price">{{ formatCents(item.priceCents) }}</span>
                <span v-if="!item.isAvailable" class="muted caption">Sold out</span>
                <button
                    v-else
                    class="btn-primary"
                    data-testid="add-menu-item"
                    :data-menu-item-id="item.id"
                    @click="handleAdd(item)"
                >
                    {{ getCartQty(item.id) > 0 ? `Add (${getCartQty(item.id)})` : "Add" }}
                </button>
            </div>
        </div>
    </template>
</template>
