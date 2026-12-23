// Runs Lighthouse (mobile and desktop) against home, login and one screening page of a running Seatline stack.
//
// chrome-launcher does not work under WSL, so this script starts Chromium itself with a remote debugging port and
// hands that port to Lighthouse.
//
// Usage: node scripts/lighthouse.mjs [--out path] [--runs 1]
// Env:   E2E_BASE_URL (default http://localhost:4173), E2E_API_URL (default http://localhost:8080),
//        CHROME_PATH (Chromium executable; defaults to the one Playwright installed).
import { spawn } from 'node:child_process'
import { mkdirSync, mkdtempSync, rmSync, writeFileSync } from 'node:fs'
import { tmpdir } from 'node:os'
import { dirname, join, resolve } from 'node:path'
import { fileURLToPath } from 'node:url'
import { chromium } from '@playwright/test'
import lighthouse from 'lighthouse'
import desktopConfig from 'lighthouse/core/config/desktop-config.js'

const here = dirname(fileURLToPath(import.meta.url))
const args = process.argv.slice(2)
const option = (name, fallback) => {
  const index = args.indexOf(`--${name}`)
  return index === -1 ? fallback : args[index + 1]
}

const baseUrl = (process.env.E2E_BASE_URL ?? 'http://localhost:4173').replace(/\/$/, '')
const apiUrl = (process.env.E2E_API_URL ?? 'http://localhost:8080').replace(/\/$/, '')
const out = resolve(option('out', join(here, '..', 'lighthouse', 'summary.md')))
const runs = Number(option('runs', '1'))
const port = 9333
const categories = ['performance', 'accessibility', 'best-practices', 'seo']

async function pickScreening() {
  const response = await fetch(`${apiUrl}/api/screenings`)
  if (!response.ok) throw new Error(`GET /api/screenings failed with ${response.status}`)
  const screenings = await response.json()
  const upcoming = screenings
    .filter((s) => s.status === 'Scheduled' && new Date(s.startsAt) > new Date())
    // Always the same hall when it can be, so two runs measure a map of the same size.
    .sort((a, b) => Number(b.hallName === 'Hall 1') - Number(a.hallName === 'Hall 1'))
  const chosen = upcoming[0] ?? screenings[0]
  if (!chosen) throw new Error('No screening to audit: seed the stack first.')
  return chosen.id
}

async function waitForChrome() {
  for (let attempt = 0; attempt < 50; attempt++) {
    try {
      if ((await fetch(`http://127.0.0.1:${port}/json/version`)).ok) return
    } catch {
      // not listening yet
    }
    await new Promise((done) => setTimeout(done, 200))
  }
  throw new Error('Chromium did not open its debugging port.')
}

const median = (values) => [...values].sort((a, b) => a - b)[Math.floor(values.length / 2)]

async function audit(url, preset) {
  const samples = []
  for (let run = 0; run < runs; run++) {
    const flags = { port, output: 'json', logLevel: 'error', onlyCategories: categories }
    const result = await lighthouse(
      url,
      preset === 'desktop' ? { ...flags, formFactor: 'desktop', screenEmulation: { disabled: true } } : flags,
      preset === 'desktop' ? desktopConfig : undefined,
    )
    const { categories: scores, audits } = result.lhr
    samples.push({
      performance: Math.round(scores.performance.score * 100),
      accessibility: Math.round(scores.accessibility.score * 100),
      bestPractices: Math.round(scores['best-practices'].score * 100),
      seo: Math.round(scores.seo.score * 100),
      cls: audits['cumulative-layout-shift'].numericValue,
      lcp: audits['largest-contentful-paint'].numericValue,
    })
  }
  const pick = (key) => median(samples.map((sample) => sample[key]))
  return {
    performance: pick('performance'),
    accessibility: pick('accessibility'),
    bestPractices: pick('bestPractices'),
    seo: pick('seo'),
    cls: pick('cls'),
    lcp: pick('lcp'),
  }
}

const executablePath = process.env.CHROME_PATH || chromium.executablePath()
const profile = mkdtempSync(join(tmpdir(), 'seatline-lighthouse-'))
const chrome = spawn(
  executablePath,
  [
    '--headless=new',
    '--no-sandbox',
    '--disable-gpu',
    `--remote-debugging-port=${port}`,
    `--user-data-dir=${profile}`,
    'about:blank',
  ],
  { stdio: 'ignore' },
)

try {
  await waitForChrome()
  const screeningId = await pickScreening()
  const pages = [
    ['Home', '/'],
    ['Login', '/login'],
    ['Screening', `/screenings/${screeningId}`],
  ]
  const rows = []
  for (const preset of ['mobile', 'desktop']) {
    for (const [name, path] of pages) {
      const row = await audit(`${baseUrl}${path}`, preset)
      rows.push(
        `| ${name} | ${preset} | ${row.performance} | ${row.accessibility} | ${row.bestPractices} | ${row.seo} | ${row.cls.toFixed(3)} | ${(row.lcp / 1000).toFixed(1)} s |`,
      )
    }
  }
  const table = [
    `Lighthouse against ${baseUrl} (${runs === 1 ? 'single run' : `median of ${runs} runs`})`,
    '',
    '| Page | Preset | Performance | Accessibility | Best practices | SEO | CLS | LCP |',
    '| --- | --- | --- | --- | --- | --- | --- | --- |',
    ...rows,
    '',
  ].join('\n')
  mkdirSync(dirname(out), { recursive: true })
  writeFileSync(out, table)
  console.log(table)
} finally {
  const exited = new Promise((done) => chrome.once('exit', done))
  chrome.kill()
  await exited
  rmSync(profile, { recursive: true, force: true, maxRetries: 5, retryDelay: 200 })
}
