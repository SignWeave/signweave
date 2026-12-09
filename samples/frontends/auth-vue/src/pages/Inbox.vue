<template>
    <div class="inbox">
        <h1>Inbox</h1>
        <p v-if="loading">Loading…</p>
        <!-- An error is shown by App.vue, which stays when this page is left (stores/notices.ts). -->
        <ul v-else-if="!notices.error" data-testid="notifications">
            <li v-for="n in notifications" :key="n.id" data-testid="notification-item">
                <strong>{{ n.title }}</strong> — {{ n.body }}
                <span class="timestamp">({{ n.createdAt }})</span>
            </li>
        </ul>
    </div>
</template>

<script setup lang="ts">
import { ref, onMounted, onBeforeUnmount } from "vue";
import { useRouter } from "vue-router";
import { useAuthStore } from "../stores/auth";
import { useNoticesStore } from "../stores/notices";
import { useNotificationsClient } from "../generated/composables/useNotificationsClient";
import { useNotificationsHub } from "../generated/composables/useNotificationsHub";
import type { Notification } from "../generated/schema";

const auth = useAuthStore();
const notices = useNoticesStore();
const router = useRouter();
const notifications = ref<Notification[]>([]);
const loading = ref(true);
let error: string | null = null;

// Both take the client of main.ts, with its token.
const { client: restClient } = useNotificationsClient();
const { client: hubClient, start, stop } = useNotificationsHub({ autoConnect: false });

// The shared connection's client is there before it connects; the handler stays across reconnects
// and is removed when the page is left.
hubClient.value.onNotificationReceived((n: Notification) => {
    notifications.value = [n, ...notifications.value];
});

onMounted(async () => {
    notices.loadStarted();
    try {
        // The generated client types the 401 the auth middleware returns for [Authorize]
        // endpoints, so an expired/missing token is a regular result, not an exception. The
        // client's onUnauthorized (main.ts) has ended the session, gone to the login already and
        // marked the 401 as handled: nothing to show here.
        const result = await restClient.value.list();
        if (result.handled) return;
        // `unexpected` marks the catch-all arm; once it's ruled out, `status` narrows the result.
        if (result.unexpected || result.status !== 200) {
            error = `HTTP ${result.status}`;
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
        error = msg;
    } finally {
        loading.value = false;
        // Also when the page has been left meanwhile: the error is the app's to show.
        notices.loadFinished(error);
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
