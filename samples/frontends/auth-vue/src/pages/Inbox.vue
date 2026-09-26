<template>
    <div class="inbox">
        <h1>Inbox</h1>
        <p v-if="loading">Loading…</p>
        <p v-else-if="error" class="error" data-testid="inbox-error">Error: {{ error }}</p>
        <ul v-else data-testid="notifications">
            <li v-for="n in notifications" :key="n.id" data-testid="notification-item">
                <strong>{{ n.title }}</strong> — {{ n.body }}
                <span class="timestamp">({{ n.createdAt }})</span>
            </li>
        </ul>
    </div>
</template>

<script setup lang="ts">
import { ref, watch, onMounted, onBeforeUnmount } from "vue";
import { useRouter } from "vue-router";
import { useAuthStore } from "../stores/auth";
import { useNotificationsClient } from "../generated/composables/useNotificationsClient";
import { useNotificationsHub } from "../generated/composables/useNotificationsHub";
import { bearerAdapter } from "../runtime";
import type { Notification } from "../generated/schema";

const auth = useAuthStore();
const router = useRouter();
const notifications = ref<Notification[]>([]);
const loading = ref(true);
const error = ref<string | null>(null);

const { client: restClient } = useNotificationsClient({ adapter: bearerAdapter });
const { client: hubClient, start, stop } = useNotificationsHub({
    url: "/hubs/notifications",
    autoConnect: false,
    accessTokenFactory: () => auth.getToken() ?? "",
});

// Hub client is null until start() succeeds; attach handler reactively when it appears.
watch(hubClient, (c, _previous, onCleanup) => {
    if (!c) return;
    const unsub = c.onNotificationReceived((n: Notification) => {
        notifications.value = [n, ...notifications.value];
    });
    onCleanup(unsub);
});

onMounted(async () => {
    try {
        // The generated client types the 401 the auth middleware returns for [Authorize]
        // endpoints, so an expired/missing token is a regular result, not an exception.
        const result = await restClient.value.list();
        if (result.status === 401) {
            auth.clear();
            router.push("/login");
            return;
        }
        // The catch-all arm ({ status: number; body: string }) also matches 200, so the
        // string check is what narrows `body` to the typed arm (see issue #98).
        if (result.status !== 200 || typeof result.body === "string") {
            error.value = `HTTP ${result.status}`;
            return;
        }
        notifications.value = result.body;

        await start();
    } catch (e: unknown) {
        // Transport errors and a rejected hub negotiate (401) still surface as exceptions.
        const msg = String(e);
        if (/401|Unauthorized/i.test(msg)) {
            auth.clear();
            router.push("/login");
            return;
        }
        error.value = msg;
    } finally {
        loading.value = false;
    }
});

onBeforeUnmount(async () => {
    try { await stop(); } catch { /* best effort */ }
});
</script>

<style scoped>
.inbox {
    padding: 24px;
}
.error {
    color: red;
}
.timestamp {
    color: #888;
    margin-left: 4px;
}
ul {
    list-style: none;
    padding: 0;
}
li {
    padding: 8px 0;
    border-bottom: 1px solid #eee;
}
</style>
