<script setup lang="ts">
import { ref, watch, onMounted, onUnmounted, inject, type Ref } from "vue";
import { useOrdersClient } from "../generated/composables/useOrdersClient";
import { ok } from "../generated/composables/useSampleBackendClient";
import { useOrderTrackingHub } from "../generated/composables/useOrderTrackingHub";
import { formatPrice } from "../utils/formatPrice";
import { HubConnectionState } from "@microsoft/signalr";
import type { Order, OrderStatus } from "../generated/schema";

const props = defineProps<{ id: string }>();

const lastError = inject<Ref<string | null>>("lastError")!;
const connectionState = inject<Ref<HubConnectionState>>("connectionState")!;
const connectionActive = inject<Ref<boolean>>("connectionActive")!;

const { client: ordersClient } = useOrdersClient();
// docs:begin vue-hub
// The connection of the provided client, shared by every page; it stays when the page is left.
const { client: hubClient, state: hubState, start } = useOrderTrackingHub({ autoConnect: false });
// docs:end vue-hub

const order = ref<Order | null>(null);
const loading = ref(true);
const cancellationReason = ref("");
const showCancelInput = ref(false);
const cancelling = ref(false);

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

const TIMELINE_STEPS: OrderStatus[] = ["placed", "accepted", "preparing", "outForDelivery", "delivered"];

function timelineClass(step: OrderStatus, currentStatus: OrderStatus): string {
    const currentIdx = TIMELINE_STEPS.indexOf(currentStatus);
    const stepIdx = TIMELINE_STEPS.indexOf(step);
    if (stepIdx < currentIdx) return "timeline-step done";
    if (stepIdx === currentIdx) return "timeline-step active";
    return "timeline-step";
}

const isCancellable = (s: OrderStatus) => ["placed", "accepted", "preparing"].includes(s);
const isOutForDelivery = (s: OrderStatus) => s === "outForDelivery";
const isCancelled = (s: OrderStatus) => s === "cancelled";

// Driver location text (only while OutForDelivery)
const driverLocationText = ref<string | null>(null);
const cancelReason = ref<string | null>(null);

// docs:begin vue-hub-events
// The client of the shared connection is there from the start. A handler registered through it
// stays across reconnects and restarts, and is removed when the page is left.
hubClient.value.onOrderStatusChanged((orderId, newStatus) => {
    if (orderId !== props.id || !order.value) return;
    order.value = { ...order.value, status: newStatus };
    if (!isCancellable(newStatus)) {
        showCancelInput.value = false;
    }
});

hubClient.value.onDriverLocationUpdated((orderId, location) => {
    if (orderId !== props.id) return;
    const ts = new Date().toLocaleTimeString();
    driverLocationText.value = `Driver is at ${location.lat.toFixed(4)}, ${location.lng.toFixed(4)}, updated ${ts}`;
});

hubClient.value.onOrderCancelled((orderId, reason) => {
    if (orderId !== props.id || !order.value) return;
    order.value = { ...order.value, status: "cancelled" };
    cancelReason.value = reason;
    showCancelInput.value = false;
});

// A call needs the connection up: the page asks for its order's events whenever it connects.
// The connection may be up already when the page opens, hence immediate.
watch(hubState, (s) => {
    connectionState.value = s;
    if (s === HubConnectionState.Connected) void hubClient.value.subscribeToOrder(props.id);
}, { immediate: true });
// docs:end vue-hub-events

// docs:begin vue-event-source
// The client cannot read a stream, but it knows the stream's URL: url builds it as a call
// would, with the base URL. Nothing is sent until the EventSource opens it.
const statusEvents = ref<OrderStatus[]>([]);
let events: EventSource | undefined;
onMounted(() => {
    events = new EventSource(ordersClient.value.events.url(props.id));
    events.onmessage = (e: MessageEvent<string>) => {
        statusEvents.value = [...statusEvents.value, JSON.parse(e.data) as OrderStatus];
    };
});
onUnmounted(() => events?.close());
// docs:end vue-event-source

async function cancelOrder(): Promise<void> {
    if (!order.value) return;
    cancelling.value = true;
    try {
        // Any answer but the 200 throws an ApiError, whose message is "HTTP <status>".
        order.value = await ok(ordersClient.value.cancel(order.value.id, {
            reason: cancellationReason.value || "Customer request",
        }));
        showCancelInput.value = false;
    } catch (err) {
        lastError.value = `Cancel failed: ${String(err)}`;
    } finally {
        cancelling.value = false;
    }
}

onMounted(async () => {
    connectionActive.value = true;
    try {
        order.value = await ok(ordersClient.value.get(props.id));
    } catch (err) {
        lastError.value = `Failed to load order: ${String(err)}`;
    } finally {
        loading.value = false;
    }
    await start();
});
</script>

<template>
    <RouterLink to="/orders" class="back-link">← My Orders</RouterLink>

    <p v-if="loading" class="muted">Loading…</p>
    <p v-else-if="!order" class="muted">Could not load order.</p>
    <template v-else>
        <div style="display:flex;align-items:center;gap:12px;flex-wrap:wrap">
            <h1>Order #{{ order.id.slice(0, 8) }}</h1>
            <span
                class="status-badge"
                :class="statusClass(order.status)"
                data-testid="status-badge"
            >{{ statusLabel(order.status) }}</span>
            <span style="margin-left:auto;font-weight:600">{{ formatPrice(order.totalCents) }}</span>
        </div>

        <!-- Timeline (cancelled state) -->
        <div v-if="isCancelled(order.status)" class="timeline mt-24">
            <div class="timeline-step active status-cancelled">Cancelled</div>
        </div>

        <!-- Timeline (normal) -->
        <div v-else class="timeline mt-24">
            <div
                v-for="step in TIMELINE_STEPS"
                :key="step"
                :class="timelineClass(step, order.status)"
            >{{ statusLabel(step) }}</div>
        </div>

        <p v-if="cancelReason" class="muted mt-8">Reason: {{ cancelReason }}</p>

        <!-- The status as server-sent events, from the URL of the streaming operation -->
        <p class="muted mt-8" data-testid="status-events">Live status: {{ statusEvents.join(" → ") }}</p>

        <!-- Driver location (OutForDelivery) -->
        <div v-if="isOutForDelivery(order.status)" class="mt-16 muted">
            {{ driverLocationText ?? "Waiting for driver location…" }}
        </div>

        <!-- Cancel controls -->
        <template v-if="isCancellable(order.status)">
            <template v-if="!showCancelInput">
                <button class="btn-danger mt-16" @click="showCancelInput = true">Cancel Order</button>
            </template>
            <template v-else>
                <div class="form-group mt-16">
                    <label for="cancel-reason">Reason for cancellation</label>
                    <input id="cancel-reason" v-model="cancellationReason" type="text" placeholder="Customer request" />
                </div>
                <div style="display:flex;gap:8px">
                    <button class="btn-danger" :disabled="cancelling" @click="cancelOrder">
                        {{ cancelling ? "Cancelling…" : "Confirm Cancel" }}
                    </button>
                    <button class="btn-ghost" @click="showCancelInput = false">Keep Order</button>
                </div>
            </template>
        </template>

        <h2 class="mt-24">Items</h2>
        <div class="mt-8">
            <div v-for="item in order.items" :key="item.menuItemId" class="menu-item-row">
                <span>{{ item.nameSnapshot }} × {{ item.quantity }}</span>
                <span>{{ formatPrice(item.unitPriceCents * item.quantity) }}</span>
            </div>
        </div>
    </template>
</template>
