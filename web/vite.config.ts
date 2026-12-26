import tailwindcss from '@tailwindcss/vite'
import react from '@vitejs/plugin-react'
import { loadEnv } from 'vite'
import { defineConfig } from 'vitest/config'
import { doorAssets } from './build/doorAssets.ts'
import { pageHead, siteFrom } from './build/pageHead.ts'

// https://vite.dev/config/
export default defineConfig(({ mode }) => ({
  plugins: [react(), tailwindcss(), pageHead(siteFrom(loadEnv(mode, import.meta.dirname, ''))), doorAssets()],
  server: { port: 5173 },
  test: { environment: 'node' },
}))
