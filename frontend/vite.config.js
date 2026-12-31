import react from '@vitejs/plugin-react'
import { defineConfig } from 'vite'

const apiTarget = process.env.AIRBRIDGE_API_URL ?? 'http://localhost:5212'

// https://vite.dev/config/
export default defineConfig({
  plugins: [react()],
  build: {
    outDir: '../Backend/wwwroot',
    emptyOutDir: true,
  },
  server: {
    host: true,
    port: 5173,
    strictPort: true,
    proxy: {
      '/api': {
        target: apiTarget,
        changeOrigin: false,
      },
    },
  },
})
