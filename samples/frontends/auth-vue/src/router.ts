import { createRouter, createWebHashHistory } from "vue-router";
import { useAuthStore } from "./stores/auth";
import Login from "./pages/Login.vue";
import Inbox from "./pages/Inbox.vue";

const router = createRouter({
    history: createWebHashHistory(),
    routes: [
        { path: "/", redirect: "/inbox" },
        { path: "/login", component: Login },
        { path: "/inbox", component: Inbox, meta: { requiresAuth: true } },
    ],
});

router.beforeEach((to, _from, next) => {
    const auth = useAuthStore();
    if (to.meta.requiresAuth && !auth.isAuthenticated) {
        next({ path: "/login" });
    } else {
        next();
    }
});

export default router;
