import { defineConfig } from "vite";

export default defineConfig({
    server: {
        port: 5173,
        proxy: {
            "/restaurants": "http://localhost:5080",
            "/orders": "http://localhost:5080",
            "/healthz": "http://localhost:5080",
            "/hubs": { target: "http://localhost:5080", ws: true, changeOrigin: true },
        },
    },
});
