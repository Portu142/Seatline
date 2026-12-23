import { defineConfig } from '@playwright/test'

// Set PLAYWRIGHT_CHROMIUM_EXECUTABLE to use an already installed Chromium instead of the one `playwright install` fetches.
const executablePath = process.env.PLAYWRIGHT_CHROMIUM_EXECUTABLE || undefined

export default defineConfig({
  testDir: './tests',
  // One stack, and nearly all in Hall 1: the specs schedule screenings that must not overlap, so they run one after another.
  workers: 1,
  fullyParallel: false,
  // No retries: a retry would re-create its screenings in the same hall (409) and hide the real failure.
  retries: 0,
  forbidOnly: !!process.env.CI,
  reporter: process.env.CI ? [['list'], ['html', { open: 'never' }]] : [['list']],
  use: {
    baseURL: process.env.E2E_BASE_URL ?? 'http://localhost:4173',
    // The UI language follows the browser locale and the cinema keeps Madrid time: pin both.
    locale: 'en-US',
    timezoneId: 'Europe/Madrid',
    viewport: { width: 1280, height: 800 },
    trace: 'retain-on-failure',
    launchOptions: { executablePath },
  },
})
