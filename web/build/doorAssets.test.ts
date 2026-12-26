import { mkdtempSync, readdirSync, readFileSync, rmSync, statSync } from 'node:fs'
import { tmpdir } from 'node:os'
import { join } from 'node:path'
import { afterAll, beforeAll, expect, test } from 'vitest'
import { build } from 'vite'
import { DOOR_ASSETS, type DoorAssets } from './doorAssets.ts'

const root = join(import.meta.dirname, '..')
const outDir = mkdtempSync(join(tmpdir(), 'seatline-build-'))
let assets: DoorAssets

beforeAll(async () => {
  await build({ root, logLevel: 'error', build: { outDir, emptyOutDir: true } })
  assets = JSON.parse(readFileSync(join(outDir, DOOR_ASSETS), 'utf8')) as DoorAssets
}, 60_000)
afterAll(() => rmSync(outDir, { recursive: true, force: true }))

const built = (start: string, end: string) =>
  readdirSync(join(outDir, 'assets'))
    .filter((file) => file.startsWith(start) && file.endsWith(end))
    .map((file) => `/assets/${file}`)

test('every file is in the build, once', () => {
  const all = [...assets.page, ...assets.reader]
  for (const file of all) expect(statSync(join(outDir, file)).size, file).toBeGreaterThan(0)
  expect(new Set(all).size).toBe(all.length)
  expect(assets.version).toMatch(/^[0-9a-f]{16}$/)
})

test('the page: all that index.html loads, the door, what it keeps on the phone, styles, fonts and the icon', () => {
  const html = readFileSync(join(outDir, 'index.html'), 'utf8')
  const used = [...html.matchAll(/(?:src|href)="(\/[^"]+)"/g)].map(([, path]) => path)
  expect(used.length).toBeGreaterThanOrEqual(3)
  expect(assets.page).toEqual(expect.arrayContaining(used))
  for (const files of [built('DoorPage-', '.js'), built('thisPhone-', '.js'), built('', '.css'), built('', '.woff2')]) {
    expect(files.length).toBeGreaterThan(0)
    expect(assets.page).toEqual(expect.arrayContaining(files))
  }
})

test('every chunk that the page imports is there too', () => {
  const all = [...assets.page, ...assets.reader]
  for (const file of all.filter((path) => path.endsWith('.js'))) {
    const code = readFileSync(join(outDir, file), 'utf8')
    for (const [, name] of code.matchAll(/(?:from|import)\s*["'`]\.\/([^"'`]+)["'`]/g)) {
      expect(all, `${file} imports ${name}`).toContain(`/assets/${name}`)
    }
  }
})

test('the reader: ZXing and its .wasm', () => {
  expect(assets.reader).toEqual(expect.arrayContaining(built('ponyfill-', '.js')))
  expect(assets.reader).toEqual(expect.arrayContaining(built('zxing_reader-', '.wasm')))
  expect(built('zxing_reader-', '.wasm')).toHaveLength(1)
})

test('nothing of the box office', () => {
  const names = [...assets.page, ...assets.reader].join()
  expect(names).not.toMatch(/AdminLayout|OverviewPage|SellPage|TicketsPage/)
})
