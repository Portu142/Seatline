// Takes the screenshots of the README and the guides and the purchase GIF from a running Seatline stack, into docs/media/.
//
// Run it against a FRESH stack with the demo catalogue (the default in docker-compose.yml), so the numbers on screen
// are the seeded ones and nothing else. The door shot admits one of today's tickets, so the door has to be open for
// today's screenings: start the stack with a wide door window. It uses the development stack's ports, so stop that
// one first (`docker compose stop`), then:
//
//   DOOR_OPENS_MINUTES_BEFORE=1440 docker compose -p seatline-media up -d --build
//   (cd e2e && npm ci && node scripts/media.mjs)
//   docker compose -p seatline-media down -v
//
// The script buys two seats for one of today's screenings as the customer, so run it before the last screening of
// the day has started. It signs in about a dozen times: give the auth rate limit a minute between two runs.
//
// Usage: node scripts/media.mjs [--out path]
// Env:   E2E_BASE_URL (default http://localhost:4173), E2E_API_URL (default http://localhost:8080),
//        CHROME_PATH (Chromium executable; defaults to the one Playwright installed),
//        E2E_DEMO_PASSWORD, E2E_TICKETS_SIGNING_KEY (default: the docker-compose.yml values).
import { execFileSync } from 'node:child_process'
import { createHmac } from 'node:crypto'
import { mkdirSync, mkdtempSync, readdirSync, rmSync, statSync } from 'node:fs'
import { tmpdir } from 'node:os'
import { dirname, join, resolve } from 'node:path'
import { fileURLToPath } from 'node:url'
import { chromium } from '@playwright/test'
import ffmpeg from 'ffmpeg-static'

const here = dirname(fileURLToPath(import.meta.url))
const args = process.argv.slice(2)
const option = (name, fallback) => {
  const index = args.indexOf(`--${name}`)
  return index === -1 ? fallback : args[index + 1]
}

const baseUrl = (process.env.E2E_BASE_URL ?? 'http://localhost:4173').replace(/\/$/, '')
const apiUrl = (process.env.E2E_API_URL ?? 'http://localhost:8080').replace(/\/$/, '')
const password = process.env.E2E_DEMO_PASSWORD ?? 'Seatline2026!'
const ticketsKey = process.env.E2E_TICKETS_SIGNING_KEY ?? 'dev-only-ticket-signing-key-change-me-0123456789'
const out = resolve(option('out', join(here, '..', '..', 'docs', 'media')))
const zone = 'Europe/Madrid'

const desktop = { width: 1280, height: 800 }
const gifSize = { width: 1100, height: 760 }
const phone = { width: 390, height: 844 }

// ---------- API ----------

async function api(path, { token, method = 'GET', body } = {}) {
  const response = await fetch(`${apiUrl}${path}`, {
    method,
    headers: {
      ...(body ? { 'Content-Type': 'application/json' } : {}),
      ...(token ? { Authorization: `Bearer ${token}` } : {}),
    },
    body: body ? JSON.stringify(body) : undefined,
  })
  if (!response.ok) throw new Error(`${method} ${path} failed with ${response.status}`)
  return response.status === 204 ? null : response.json()
}

const login = (email) => api('/api/auth/login', { method: 'POST', body: { email, password } })

const cinemaDay = (instant) => new Date(instant).toLocaleDateString('en-CA', { timeZone: zone })

/** Today's screening of Hall 1 with most seats taken that has not started: the GIF buys there and the door admits it. */
async function pickScreening() {
  const screenings = await api('/api/screenings')
  const today = cinemaDay(Date.now())
  const candidates = screenings.filter(
    (s) =>
      s.hallName === 'Hall 1' &&
      s.status === 'Scheduled' &&
      new Date(s.startsAt) > new Date() &&
      cinemaDay(s.startsAt) === today,
  )
  if (candidates.length === 0) throw new Error('No screening left today in Hall 1: run the script earlier in the day.')
  let best = null
  for (const screening of candidates) {
    const map = await api(`/api/screenings/${screening.id}/seats`)
    const sold = map.seats.filter((seat) => seat.state !== 'available').length
    if (!best || sold > best.sold) best = { screening, map, sold }
  }
  return best
}

/** `count` adjacent free seats, as close to the middle of the hall as possible. */
function middleSeats(map, count) {
  const rows = [...new Set(map.seats.map((seat) => seat.row))]
  const middleRow = (rows.length - 1) / 2
  const seatsPerRow = Math.max(...map.seats.map((seat) => seat.number))
  const middleSeat = (seatsPerRow + 1) / 2
  let best = null
  for (const [rowIndex, row] of rows.entries()) {
    const seats = map.seats.filter((seat) => seat.row === row).sort((a, b) => a.number - b.number)
    for (let start = 0; start + count <= seats.length; start++) {
      const run = seats.slice(start, start + count)
      if (run.some((seat) => seat.state !== 'available' || seat.kind !== 'Standard')) continue
      // Stay on one side of the aisle.
      if (run[0].number <= seatsPerRow / 2 && run[count - 1].number > seatsPerRow / 2) continue
      const centre = (run[0].number + run[count - 1].number) / 2
      const distance = Math.abs(rowIndex - middleRow - 1) * 2 + Math.abs(centre - middleSeat)
      if (!best || distance < best.distance) best = { run, distance }
    }
  }
  if (!best) throw new Error(`No ${count} adjacent free seats left.`)
  return best.run
}

/** The past day whose screenings all sold a believable share of the hall, with the most tickets. */
async function pickSalesDay(adminToken) {
  let best = null
  for (let back = 1; back <= 7; back++) {
    const date = cinemaDay(Date.now() - back * 86_400_000)
    const day = await api(`/api/admin/sales?date=${date}`, { token: adminToken })
    if (day.screenings.length === 0) continue
    const lowest = Math.min(...day.screenings.map((s) => s.ticketsSold / s.capacity))
    if (lowest < 0.1) continue
    if (!best || day.ticketsSold > best.ticketsSold) best = { date, back, ticketsSold: day.ticketsSold }
  }
  if (!best) throw new Error('No past day with sales: the stack has no seeded sales.')
  return best
}

function ticketCode(ticketId) {
  const payload = `SL1.${ticketId.replaceAll('-', '')}`
  return `${payload}.${createHmac('sha256', ticketsKey).update(payload).digest('base64url')}`
}

// ---------- Browser ----------

const browser = await chromium.launch({ executablePath: process.env.CHROME_PATH || undefined })

/** A browser context signed in as `email` (or anonymous), in the given theme. */
async function open(email, { theme = 'light', viewport = desktop, video, motion = 'reduce' } = {}) {
  const context = await browser.newContext({
    viewport,
    deviceScaleFactor: 2,
    locale: 'en-US',
    timezoneId: zone,
    colorScheme: theme,
    reducedMotion: motion,
    ...(video ? { recordVideo: { dir: video, size: viewport } } : {}),
  })
  const refreshToken = email ? (await login(email)).refreshToken : null
  // Refresh tokens are single use: hand the first one over once, then the app keeps rotating its own.
  await context.addInitScript(
    ({ theme, refreshToken }) => {
      // Answered, so that the notice is not in the pictures and the theme is kept.
      localStorage.setItem('seatline.storageChoice', 'all')
      localStorage.setItem('seatline-theme', theme)
      if (refreshToken && !sessionStorage.getItem('media-signed-in')) {
        sessionStorage.setItem('media-signed-in', '1')
        localStorage.setItem('seatline.refreshToken', refreshToken)
      }
    },
    { theme, refreshToken },
  )
  return context
}

const seatButton = (page, seat) => page.getByRole('button', { name: `Row ${seat.row}, seat ${seat.number}, available` })

async function settle(page) {
  await page.waitForLoadState('networkidle')
  await page.evaluate(() => document.fonts.ready)
}

/** The whole page down to the footer (the footer only repeats the demo notice). */
async function aboveFooter(page) {
  const footer = await page.locator('footer').boundingBox()
  return { x: 0, y: 0, width: page.viewportSize().width, height: Math.ceil(footer.y) }
}

/** A full-width band around the laid-out content of `element` (overlays and edge bars left out), plus a margin. */
async function around(element, margin) {
  const { top, bottom } = await element.evaluate((root) => {
    const rects = [...root.children]
      .filter((node) => getComputedStyle(node).position !== 'absolute')
      .map((node) => node.getBoundingClientRect())
      .filter((rect) => rect.width > 0 && rect.height > 0)
    return { top: Math.min(...rects.map((r) => r.top)), bottom: Math.max(...rects.map((r) => r.bottom)) }
  })
  const width = element.page().viewportSize().width
  return { x: 0, y: Math.max(0, top - margin), width, height: bottom - top + 2 * margin }
}

async function shoot(target, name, options = {}) {
  await target.screenshot({ path: join(out, name), ...options })
  console.log(`  ${name}`)
}

mkdirSync(out, { recursive: true })
const { screening, map } = await pickScreening()
console.log(`Screening: ${screening.movieTitle} at ${screening.startsAt}`)

try {
  // 1. Hero: the billboard, desktop, dark.
  {
    const context = await open(null, { theme: 'dark' })
    const page = await context.newPage()
    await page.goto(`${baseUrl}/`)
    await settle(page)
    await shoot(page, 'hero.png')
    await context.close()
  }

  // 2. Seat map with three seats chosen (nothing is held: choosing is local until Continue).
  {
    const context = await open('customer@seatline.dev')
    const page = await context.newPage()
    await page.goto(`${baseUrl}/screenings/${screening.id}`)
    await settle(page)
    for (const seat of middleSeats(map, 3)) await seatButton(page, seat).click()
    await shoot(page, 'seat-map.png', { fullPage: true, clip: await aboveFooter(page) })
    await context.close()
  }

  // 3. GIF: choose two seats, pay on the simulated page, open a ticket's QR.
  {
    const videoDir = mkdtempSync(join(tmpdir(), 'seatline-media-'))
    const context = await open('customer@seatline.dev', { viewport: gifSize, video: videoDir, motion: 'no-preference' })
    const page = await context.newPage()
    const started = Date.now()
    await page.goto(`${baseUrl}/screenings/${screening.id}`)
    await settle(page)
    const ready = (Date.now() - started) / 1000
    await page.waitForTimeout(1200)
    // Bring the seat map into view first, smoothly, so clicking a seat never makes the page jump.
    await page
      .getByText('Screen', { exact: true })
      .evaluate((label) =>
        window.scrollTo({ top: label.getBoundingClientRect().top + window.scrollY - 140, behavior: 'smooth' }),
      )
    await page.waitForTimeout(1200)
    for (const seat of middleSeats(map, 2)) {
      await seatButton(page, seat).click()
      await page.waitForTimeout(900)
    }
    await page.getByRole('button', { name: 'Continue' }).click()
    await page.getByRole('button', { name: /^Pay / }).waitFor()
    await page.waitForTimeout(1200)
    await page.getByRole('button', { name: /^Pay / }).click()
    await page.waitForURL(/\/pay\/simulated\//)
    await settle(page)
    await page.waitForTimeout(1200)
    await page.getByRole('button', { name: /^Pay / }).click()
    await page.getByRole('heading', { name: 'Purchase confirmed' }).waitFor()
    await settle(page)
    await page.waitForTimeout(1500)
    // End on the ticket itself: its QR, full screen.
    const showQr = page.getByRole('button', { name: /^Show QR for / }).first()
    await showQr.evaluate((button) => button.scrollIntoView({ behavior: 'smooth', block: 'center' }))
    await page.waitForTimeout(900)
    await showQr.click()
    await page.waitForTimeout(2800)
    const length = (Date.now() - started) / 1000 - ready
    await context.close()
    const [video] = readdirSync(videoDir)
    const gif = join(out, 'choosing-seats.gif')
    // Size: drop frames that barely change (the video encoder's noise), one shared 64-colour palette (the UI uses
    // few colours), no dithering, and only the changed rectangle written per frame.
    const filters = [
      `mpdecimate,fps=8,scale=${gifSize.width}:-1:flags=lanczos,split[a][b]`,
      '[a]palettegen=max_colors=64:stats_mode=diff[p]',
      '[b][p]paletteuse=dither=none:diff_mode=rectangle',
    ].join(';')
    execFileSync(ffmpeg, [
      '-y',
      '-loglevel',
      'error',
      '-ss',
      ready.toFixed(2),
      '-t',
      length.toFixed(2),
      '-i',
      join(videoDir, video),
      '-vf',
      filters,
      '-fps_mode',
      'vfr',
      gif,
    ])
    rmSync(videoDir, { recursive: true, force: true })
    const megabytes = statSync(gif).size / 1024 / 1024
    console.log(`  choosing-seats.gif (${length.toFixed(1)} s, ${megabytes.toFixed(2)} MB)`)
    if (megabytes > 3) throw new Error('The GIF is over 3 MB: shorten the pauses or lower the frame rate.')
  }

  // 4. The door admits one of the tickets just bought: phone, full-screen verdict.
  {
    const customer = await login('customer@seatline.dev')
    const tickets = await api('/api/tickets', { token: customer.accessToken })
    const ticket = tickets.find((t) => t.screening.id === screening.id && t.status === 'Valid')
    if (!ticket) throw new Error('The purchase left no valid ticket for the door.')
    const context = await open('validator@seatline.dev', { viewport: phone })
    const page = await context.newPage()
    await page.goto(`${baseUrl}/door`)
    await settle(page)
    await page.getByLabel('Screening').selectOption(screening.id)
    await page.getByLabel('or type the code').fill(ticketCode(ticket.id))
    await page.getByRole('button', { name: 'Check' }).click()
    await page.getByRole('alert').getByRole('heading', { name: 'Valid' }).waitFor()
    await page.waitForTimeout(500)
    await shoot(page, 'door-valid.png', { clip: await around(page.getByRole('alert'), 40) })
    await context.close()
  }

  // 5. Box office sales for a full past day.
  {
    const admin = await login('admin@seatline.dev')
    const day = await pickSalesDay(admin.accessToken)
    const context = await open('admin@seatline.dev')
    const page = await context.newPage()
    await page.goto(`${baseUrl}/admin/sales`)
    await settle(page)
    await page
      .getByRole('group', { name: /day/i })
      .getByRole('button')
      .nth(7 - day.back)
      .click()
    await settle(page)
    // The bars grow to their width: let them finish.
    await page.waitForTimeout(1200)
    await shoot(page, 'sales.png', { fullPage: true, clip: await aboveFooter(page) })
    await context.close()
  }

  // 6. The overview, with the weeks of history that the API seeds in the background after it starts.
  {
    const context = await open('admin@seatline.dev', { viewport: { width: 1280, height: 910 } })
    const page = await context.newPage()
    await page.goto(`${baseUrl}/admin/overview`)
    await settle(page)
    await page.waitForTimeout(1200)
    await shoot(page, 'overview.png')
    await context.close()
  }

  // 7. The plan editor, on the hall with the most uneven plan.
  {
    const context = await open('admin@seatline.dev')
    const page = await context.newPage()
    await page.goto(`${baseUrl}/admin/halls`)
    await settle(page)
    await page
      .getByRole('link', { name: /^Duplicate/ })
      .last()
      .click()
    await page.locator('main input').first().waitFor()
    await settle(page)
    await shoot(page, 'hall-editor.png', { fullPage: true, clip: await aboveFooter(page) })
    await context.close()
  }

  // 8. My tickets on a phone.
  {
    const context = await open('customer@seatline.dev', { viewport: phone })
    const page = await context.newPage()
    await page.goto(`${baseUrl}/tickets`)
    await settle(page)
    await shoot(page, 'mobile-tickets.png')
    await context.close()
  }
} finally {
  await browser.close()
}
