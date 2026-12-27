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
  // The cinema's time zone: the tests expect its hours, whatever the zone of the machine that runs them.
  test: { environment: 'node', env: { TZ: 'Europe/Madrid' } },
}))
