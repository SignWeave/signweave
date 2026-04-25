import { defineConfig } from "vite";
import vue from "@vitejs/plugin-vue";

// https://vite.dev/config/
export default defineConfig({
    plugins: [vue()],
    server: {
        port: 5180,
        proxy: {
            "/auth": "http://localhost:5081",
            "/notifications": "http://localhost:5081",
            "/healthz": "http://localhost:5081",
            "/hubs": { target: "http://localhost:5081", ws: true, changeOrigin: true },
        },
    },
});
