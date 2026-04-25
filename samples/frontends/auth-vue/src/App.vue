<template>
    <div>
        <nav v-if="auth.isAuthenticated" class="nav">
            <button data-testid="logout" @click="logout">Logout</button>
            <button data-testid="expire-token" @click="expireToken">Expire token (simulate)</button>
        </nav>
        <router-view />
    </div>
</template>

<script setup lang="ts">
import { useAuthStore } from "./stores/auth";
import { useRouter } from "vue-router";

const auth = useAuthStore();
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
button {
    padding: 6px 12px;
    cursor: pointer;
}
</style>
