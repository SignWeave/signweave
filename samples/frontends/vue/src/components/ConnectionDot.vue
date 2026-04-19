<script setup lang="ts">
import { inject, computed, type Ref } from "vue";
import { HubConnectionState } from "@microsoft/signalr";

const connectionState = inject<Ref<HubConnectionState>>("connectionState")!;
const connectionActive = inject<Ref<boolean>>("connectionActive")!;

const dotColor = computed(() => {
    if (!connectionActive.value) return "var(--dot-inactive)";
    switch (connectionState.value) {
        case HubConnectionState.Connected: return "var(--dot-connected)";
        case HubConnectionState.Reconnecting: return "var(--dot-reconnecting)";
        default: return "var(--dot-disconnected)";
    }
});

const dotTitle = computed(() =>
    connectionActive.value ? String(connectionState.value) : "No hub active"
);
</script>

<template>
    <span class="connection-dot" :style="{ background: dotColor }" :title="dotTitle" />
</template>
