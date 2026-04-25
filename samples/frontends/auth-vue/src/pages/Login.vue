<template>
    <div class="login">
        <h1>Login</h1>
        <form @submit.prevent="onSubmit">
            <div>
                <label>Username
                    <input v-model="username" data-testid="username" required />
                </label>
            </div>
            <div>
                <label>Password
                    <input v-model="password" type="password" data-testid="password" required />
                </label>
            </div>
            <button type="submit" :disabled="loading" data-testid="login-submit">
                {{ loading ? "Logging in…" : "Login" }}
            </button>
            <p v-if="error" class="error" data-testid="login-error">{{ error }}</p>
        </form>
    </div>
</template>

<script setup lang="ts">
import { ref } from "vue";
import { useRouter } from "vue-router";
import { useAuthStore } from "../stores/auth";

const router = useRouter();
const auth = useAuthStore();
const username = ref("demo");
const password = ref("demo");
const error = ref<string | null>(null);
const loading = ref(false);

async function onSubmit() {
    loading.value = true;
    error.value = null;
    try {
        // Direct fetch — the login endpoint is unauthenticated and we have no
        // generated client for it (auth is its own concern, intentionally).
        const resp = await fetch("/auth/login", {
            method: "POST",
            headers: { "Content-Type": "application/json" },
            body: JSON.stringify({ username: username.value, password: password.value }),
        });
        if (!resp.ok) {
            error.value = `Login failed: ${resp.status}`;
            return;
        }
        const json = await resp.json();
        auth.setToken(json.token, new Date(json.expiresAt));
        router.push("/inbox");
    } catch (e) {
        error.value = String(e);
    } finally {
        loading.value = false;
    }
}
</script>

<style scoped>
.login {
    padding: 24px;
    max-width: 400px;
    margin: auto;
}
.error {
    color: red;
}
input {
    margin-left: 8px;
    padding: 4px 8px;
}
form > div {
    margin-bottom: 12px;
}
</style>
