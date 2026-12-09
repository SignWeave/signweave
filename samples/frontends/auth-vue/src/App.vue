<template>
    <div data-testid="app" :data-loads-finished="notices.loadsFinished">
        <nav v-if="auth.isAuthenticated" class="nav">
            <button data-testid="logout" @click="logout">Logout</button>
            <button data-testid="expire-token" @click="expireToken">Expire token (simulate)</button>
        </nav>
        <!-- The error a page reported; it stays when the page is left (stores/notices.ts). -->
        <p v-if="notices.error" class="app-error" data-testid="app-error">Error: {{ notices.error }}</p>
        <router-view />
    </div>
</template>

<script setup lang="ts">
import { useAuthStore } from "./stores/auth";
import { useNoticesStore } from "./stores/notices";
import { useRouter } from "vue-router";

const auth = useAuthStore();
const notices = useNoticesStore();
const router = useRouter();

function logout() {
    auth.clear();
    router.push("/login");
}

function expireToken() {
    auth.clear();
    router.push("/login");
}
</script>

<style>
.nav {
    padding: 8px;
    background: #eee;
    display: flex;
    gap: 8px;
}
.app-error {
    color: red;
    padding: 8px;
}
button {
    padding: 6px 12px;
    cursor: pointer;
}
</style>
