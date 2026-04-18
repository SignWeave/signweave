<script setup lang="ts">
import { ref, onMounted, inject, type Ref } from "vue";
import { useRouter } from "vue-router";
import { useOrdersClient } from "../generated/composables/useOrdersClient";
import { fetchAdapter } from "../runtime";
import type { Order, OrderStatus } from "../generated/schema";

const lastError = inject<Ref<string | null>>("lastError")!;
const { client } = useOrdersClient({ adapter: fetchAdapter });
const router = useRouter();

const orders = ref<Order[]>([]);
const loading = ref(true);

function formatCents(cents: number): string {
    const euros = Math.floor(cents / 100);
    const c = Math.abs(cents % 100);
    return `€${euros}.${c.toString().padStart(2, "0")}`;
}

function statusLabel(s: OrderStatus): string {
    const map: Record<OrderStatus, string> = {
        placed: "Placed",
        accepted: "Accepted",
        preparing: "Preparing",
        outForDelivery: "Out for Delivery",
        delivered: "Delivered",
        cancelled: "Cancelled",
    };
    return map[s] ?? s;
}

function statusClass(s: OrderStatus): string {
    const map: Record<OrderStatus, string> = {
        placed: "status-placed",
        accepted: "status-accepted",
        preparing: "status-preparing",
        outForDelivery: "status-outfordelivery",
        delivered: "status-delivered",
        cancelled: "status-cancelled",
    };
    return map[s] ?? "";
}

onMounted(async () => {
    try {
        const page = await client.value.list(10);
        orders.value = page.items;
        if (page.nextCursor) {
            console.log("[orders] nextCursor:", page.nextCursor, "(ignored in v1)");
        }
    } catch (err) {
        lastError.value = `Failed to load orders: ${String(err)}`;
    } finally {
        loading.value = false;
    }
});
</script>

<template>
    <h1>My Orders</h1>
    <p v-if="loading" class="muted mt-16">Loading…</p>
    <p v-else-if="orders.length === 0" class="muted mt-16">
        No orders yet. <RouterLink to="/" class="back-link">Order something!</RouterLink>
    </p>
    <div v-else class="mt-16">
        <div
            v-for="order in orders"
            :key="order.id"
            class="menu-item-row"
            style="cursor:pointer"
            @click="router.push(`/orders/${order.id}`)"
        >
            <div class="menu-item-info">
                <span class="menu-item-name">#{{ order.id.slice(0, 8) }}</span>
                <p class="caption muted">{{ new Date(order.placedAt).toLocaleString("de-DE") }}</p>
            </div>
            <div class="menu-item-actions">
                <span class="status-badge" :class="statusClass(order.status)" data-testid="status-badge">
                    {{ statusLabel(order.status) }}
                </span>
                <span>{{ formatCents(order.totalCents) }}</span>
                <button class="btn-ghost" @click.stop="router.push(`/orders/${order.id}`)">View</button>
            </div>
        </div>
    </div>
</template>
