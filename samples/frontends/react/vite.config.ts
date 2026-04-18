import { defineConfig } from 'vite'
import react from '@vitejs/plugin-react'

// https://vite.dev/config/
export default defineConfig({
    plugins: [react()],
    server: {
        port: 5174,
        proxy: {
            "/restaurants": "http://localhost:5080",
            "/orders": "http://localhost:5080",
            "/healthz": "http://localhost:5080",
            "/hubs": { target: "http://localhost:5080", ws: true, changeOrigin: true },
        },
    },
})
