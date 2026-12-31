<script setup lang="ts">
import { inject, watch, type Ref } from "vue";
import { useRouter } from "vue-router";
import { useMutation, useQuery, useQueryClient } from "@tanstack/vue-query";
import { useSampleBackendQueries } from "../generated/client";
import { formatPrice } from "../utils/formatPrice";
import type { OrderStatus } from "../generated/schema";

const lastError = inject<Ref<string | null>>("lastError")!;
const router = useRouter();

const isCancellable = (s: OrderStatus) => ["placed", "accepted", "preparing"].includes(s);

// The orders page uses the TanStack Query building blocks (tanstackQuery: true): the list is a
// query, cancelling is a mutation, and a cancel marks the cached orders stale.
// docs:begin vue-query
const q = useSampleBackendQueries();
const queryClient = useQueryClient();

// A getter: useQuery reads it again when a ref it uses changes.
const orders = useQuery(() => q.orders.queries.list({ pageSize: 20 }));

const cancel = useMutation({
    ...q.orders.mutations.cancel(),
    // Every query of the orders controller is stale now: the list loads again.
    onSuccess: () => queryClient.invalidateQueries({ queryKey: q.orders.keys.all() }),
});

function cancelOrder(id: string): void {
    cancel.mutate({ id, body: { reason: "Customer request" } });
}
// docs:end vue-query

// docs:begin vue-query-select
// With select, keep the getter: the result's data has the type that select returns (a number).
const openCount = useQuery(() => ({
    ...q.orders.queries.list({ pageSize: 20 }),
    select: page => page.items.filter(order => isCancellable(order.status)).length,
}));
// docs:end vue-query-select

// data is the body of the 200; error is an Error: an ApiError for a status that is no success, or what was thrown (a network error).
watch(orders.error, err => {
    if (err) lastError.value = `Failed to load orders: ${String(err)}`;
});
watch(cancel.error, err => {
    if (err) lastError.value = `Cancel failed: ${String(err)}`;
});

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
</script>

<template>
    <h1>My Orders</h1>
    <p v-if="openCount.data.value !== undefined" class="muted" data-testid="open-count">
        {{ openCount.data.value }} open
    </p>
    <p v-if="orders.isPending.value" class="muted mt-16">Loading…</p>
    <p v-else-if="!orders.data.value?.items.length" class="muted mt-16">
        No orders yet. <RouterLink to="/" class="back-link">Order something!</RouterLink>
    </p>
    <div v-else class="mt-16">
        <div
            v-for="order in orders.data.value.items"
            :key="order.id"
            class="menu-item-row"
            style="cursor:pointer"
            data-testid="order-row"
            :data-order-id="order.id"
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
                <span>{{ formatPrice(order.totalCents) }}</span>
                <button
                    v-if="isCancellable(order.status)"
                    class="btn-ghost"
                    data-testid="cancel-order"
                    :disabled="cancel.isPending.value"
                    @click.stop="cancelOrder(order.id)"
                >
                    Cancel
                </button>
                <button class="btn-ghost" @click.stop="router.push(`/orders/${order.id}`)">View</button>
            </div>
        </div>
    </div>
</template>
