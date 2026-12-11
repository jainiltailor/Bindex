import react from '@vitejs/plugin-react'
import { defineConfig } from 'vite'

// During local development the API runs on port 5080; requests to /api are forwarded to it.
export default defineConfig({
  plugins: [react()],
  server: {
    port: 5173,
    proxy: {
      '/api': {
        target: 'http://localhost:5080',
        changeOrigin: true,
      },
    },
  },
})
