import tailwindcss from '@tailwindcss/vite'
import react from '@vitejs/plugin-react'
import { defineConfig } from 'vitest/config'
import { doorAssets } from './build/doorAssets.ts'

// https://vite.dev/config/
export default defineConfig({
  plugins: [react(), tailwindcss(), doorAssets()],
  server: { port: 5173 },
  test: { environment: 'node' },
})
