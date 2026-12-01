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
import { useAuthClient } from "../generated/composables/useAuthClient";

const router = useRouter();
const auth = useAuthStore();
// The app's one client (main.ts). Signing in is anonymous, so a wrong password is the 401 arm
// of this call, and the client's onUnauthorized, which ends a session, is not called for it.
const { client } = useAuthClient();
const username = ref("demo");
const password = ref("demo");
const error = ref<string | null>(null);
const loading = ref(false);

async function onSubmit() {
    loading.value = true;
    error.value = null;
    try {
        const result = await client.value.login({ username: username.value, password: password.value });
        if (!result.unexpected && result.status === 401) {
            error.value = "Wrong user name or password.";
            return;
        }
        if (result.unexpected || result.status !== 200) {
            error.value = `Login failed: HTTP ${result.status}`;
            return;
        }
        auth.setToken(result.body.token, new Date(result.body.expiresAt));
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
