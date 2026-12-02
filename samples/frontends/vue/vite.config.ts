import { defineConfig } from "vite";
import vue from "@vitejs/plugin-vue";

// https://vite.dev/config/
export default defineConfig({
    plugins: [vue()],
    server: {
        port: 5174,
        proxy: {
            "/restaurants": "http://localhost:5080",
            "/orders": "http://localhost:5080",
            "/files": "http://localhost:5080",
            "/healthz": "http://localhost:5080",
            "/hubs": { target: "http://localhost:5080", ws: true, changeOrigin: true },
        },
    },
});
