<script setup lang="ts">
import { inject, watch, type Ref } from "vue";

const lastError = inject<Ref<string | null>>("lastError")!;

watch(lastError, (msg) => {
    if (msg) {
        setTimeout(() => {
            lastError.value = null;
        }, 4000);
    }
});
</script>

<template>
    <div v-if="lastError" class="error-toast">
        {{ lastError }}
    </div>
</template>
