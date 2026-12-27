import { defineConfig } from 'vite'
import react from '@vitejs/plugin-react'

// The backend only accepts requests whose Origin equals its Host header, so the Host is passed on unchanged
// (changeOrigin stays off).
const backend = `http://127.0.0.1:${process.env.DCX_OPS_PORT ?? 20700}`

export default defineConfig({
  plugins: [react()],
  server: {
    host: '127.0.0.1',
    port: Number(process.env.DCX_OPS_CLIENT_PORT ?? 20720),
    strictPort: true,
    proxy: { '/api': { target: backend, ws: true } },
  },
  build: {
    outDir: '../dcx-ops-web/Src/Main/wwwroot',
    emptyOutDir: true,
    chunkSizeWarningLimit: 1000, // served from the same PC
  },
})
