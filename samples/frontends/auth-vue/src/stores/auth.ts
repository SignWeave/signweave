import { defineStore } from "pinia";
import { ref, computed } from "vue";

const STORAGE_KEY = "auth-demo-token";

export const useAuthStore = defineStore("auth", () => {
    const token = ref<string | null>(localStorage.getItem(STORAGE_KEY));
    const expiresAt = ref<Date | null>(null);

    const isAuthenticated = computed(() => token.value !== null);

    function setToken(t: string, exp: Date) {
        token.value = t;
        expiresAt.value = exp;
        localStorage.setItem(STORAGE_KEY, t);
    }

    function clear() {
        token.value = null;
        expiresAt.value = null;
        localStorage.removeItem(STORAGE_KEY);
    }

    function getToken(): string | null {
        return token.value;
    }

    return { token, expiresAt, isAuthenticated, setToken, clear, getToken };
});
