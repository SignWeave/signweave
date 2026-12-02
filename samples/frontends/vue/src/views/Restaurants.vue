<script setup lang="ts">
import { ref, onMounted, inject, type Ref } from "vue";
import { useRouter } from "vue-router";
import { useFilesClient } from "../generated/composables/useFilesClient";
import { useRestaurantsClient } from "../generated/composables/useRestaurantsClient";
import { ok } from "../generated/composables/useSampleBackendClient";
import type { RestaurantSummary } from "../generated/schema";

const lastError = inject<Ref<string | null>>("lastError")!;

// docs:begin vue-client
const { client } = useRestaurantsClient();
// docs:end vue-client

// docs:begin vue-download-link
// The URL of the report, for a plain link: the browser downloads it, and nothing is sent before.
const { client: files } = useFilesClient();
const reportUrl = files.value.report.url();
// docs:end vue-download-link
const router = useRouter();

const restaurants = ref<RestaurantSummary[]>([]);
const loading = ref(true);

function formatAddress(a: { line1: string; line2: string | null; city: string; postalCode: string; country: string }): string {
    const parts = [a.line1];
    if (a.line2) parts.push(a.line2);
    parts.push(`${a.postalCode} ${a.city}`);
    return parts.join(", ");
}

// docs:begin vue-call
onMounted(async () => {
    try {
        // ok(): the body of the 200, or an ApiError for any other answer.
        const page = await ok(client.value.list(10));
        restaurants.value = page.items;
        if (page.nextCursor) {
            console.log("[restaurants] nextCursor:", page.nextCursor, "(ignored in v1)");
        }
    } catch (err) {
        lastError.value = `Failed to load restaurants: ${String(err)}`;
    } finally {
        loading.value = false;
    }
});
// docs:end vue-call
</script>

<template>
    <h1>Restaurants</h1>
    <p class="muted"><a :href="reportUrl" download data-testid="report-link">Download the report (CSV)</a></p>
    <p v-if="loading" class="muted">Loading…</p>
    <p v-else-if="restaurants.length === 0" class="muted">No restaurants found.</p>
    <div v-else class="restaurant-grid">
        <div
            v-for="r in restaurants"
            :key="r.id"
            class="card"
            data-testid="restaurant-card"
            :data-restaurant-name="r.name"
            @click="router.push(`/restaurants/${r.id}`)"
        >
            <h2>{{ r.name }}</h2>
            <p class="caption muted">{{ formatAddress(r.address) }}</p>
        </div>
    </div>
</template>
