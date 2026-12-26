import { readFileSync } from 'node:fs'
import { join } from 'node:path'
import { afterEach, beforeEach, describe, expect, test as always, vi } from 'vitest'

const read = (path: string) => readFileSync(join(import.meta.dirname, path), 'utf8')
const source = read('../public/door-sw.js')
const emergency = read('../emergency/door-sw.js')
/** With the emergency worker published (see docs/deployment.md) there is nothing of the usual one to test. */
const test = always.skipIf(source === emergency)
const SITE = 'https://seatline.test'
const at = (path: string) => new URL(path, SITE).href

/** A promise answered from outside. */
function deferred<T>() {
  let resolve!: (value: T) => void
  const promise = new Promise<T>((done) => (resolve = done))
  return { promise, resolve }
}

/** The Cache API, as far as the worker uses it. */
class FakeCache {
  readonly entries = new Map<string, { body: ArrayBuffer; type: string }>()
  async put(path: string, response: Response) {
    if (full?.(path)) throw new DOMException('full', 'QuotaExceededError')
    this.entries.set(at(path), {
      body: await response.arrayBuffer(),
      type: response.headers.get('content-type') ?? '',
    })
  }
  async match(path: string) {
    const entry = this.entries.get(at(path))
    return entry && new Response(entry.body, { headers: { 'content-type': entry.type } })
  }
  async keys() {
    return [...this.entries.keys()].map((url) => ({ url }))
  }
}
let stored: Map<string, FakeCache>
const caches = {
  async open(name: string) {
    if (!stored.has(name)) stored.set(name, new FakeCache())
    return stored.get(name)!
  },
  keys: async () => [...stored.keys()],
  delete: async (name: string) => stored.delete(name),
  async match(path: string) {
    for (const cache of stored.values()) {
      const found = await cache.match(path)
      if (found) return found
    }
  },
}

let full: ((path: string) => boolean) | null
let openPages: string[]
type Answer = () => Response | Promise<Response>
let site: Map<string, Answer>
let asked: string[]
let queue: Promise<unknown>
const kept = vi.fn()
let start: (code: string) => void
const unregister = vi.fn(async () => true)
let listeners: Record<string, (event: unknown) => void>

const reply =
  (body: string, type: string, status = 200): Answer =>
  () =>
    new Response(body, { status, headers: { 'content-type': type } })
const html = (n: number) => `<script src="/assets/index-${n}.js"></script><link href="/assets/style-1.css">`
const filesOf = (n: number) => ({
  page: [`/assets/index-${n}.js`, `/assets/door-${n}.js`, '/assets/style-1.css', '/favicon.svg'],
  reader: ['/assets/reader-1.js', '/assets/reader-1.wasm'],
})

/** Publishes a version of the site, and takes the other's files away. The host answers its page for what it lacks. */
function publish(n: number) {
  site = new Map([
    ['/door', reply(html(n), 'text/html')],
    ['/door-assets.json', reply(JSON.stringify({ version: `v${n}`, ...filesOf(n) }), 'application/json')],
  ])
  for (const path of [...filesOf(n).page, ...filesOf(n).reader]) {
    site.set(path, reply(`${path} of ${n}`, path.endsWith('.wasm') ? 'application/wasm' : 'text/javascript'))
  }
}
const disconnect = () => {
  site = new Map([['*', () => Promise.reject(new TypeError('Failed to fetch'))]])
}

beforeEach(() => {
  stored = new Map()
  full = null
  openPages = []
  asked = []
  queue = Promise.resolve()
  kept.mockClear()
  listeners = {}
  publish(1)
  const fetch = async (input: string | { url: string }) => {
    const path = new URL(typeof input === 'string' ? input : input.url, SITE).pathname
    asked.push(path)
    return (site.get('*') ?? site.get(path) ?? reply('<html>', 'text/html'))()
  }
  const self = {
    location: { origin: SITE },
    skipWaiting: vi.fn(async () => {}),
    registration: { unregister },
    clients: { claim: vi.fn(async () => {}) },
    navigator: {
      locks: {
        request: (_name: string, work: () => Promise<unknown>) => (queue = queue.then(work, work)),
        query: async () => ({ held: openPages.map((path) => ({ name: `seatline.door-page:${path}` })) }),
      },
    },
    addEventListener: (type: string, listener: (event: unknown) => void) => (listeners[type] = listener),
  }
  start = (code) => {
    listeners = {}
    // oxlint-disable-next-line no-new-func
    new Function('self', 'caches', 'fetch', code)(self, caches, fetch)
  }
  start(source)
})
afterEach(() => vi.useRealTimers())

async function tell(type: string) {
  const answer = deferred<unknown>()
  listeners.message({ data: { type }, ports: [{ postMessage: answer.resolve }], waitUntil: () => {} })
  return answer.promise
}
/** What the worker answers to a request, or `null` when it leaves it to the browser. */
function request(url: string, more: { mode?: string; method?: string } = {}): Promise<Response> | null {
  let answer: Promise<Response> | null = null
  listeners.fetch({
    request: { url: new URL(url, SITE).href, method: 'GET', mode: 'cors', ...more },
    waitUntil: kept,
    respondWith: (response: Promise<Response>) => (answer = response),
  })
  return answer
}
const open = (path = '/door') => request(path, { mode: 'navigate' })
const text = async (response: Promise<Response> | null) => (await response!).text()
const whole = { page: true, reader: true }

test('it saves a version whole, and then the page and its files open without a connection', async () => {
  expect(await tell('status')).toEqual({ page: false, reader: false })
  expect(await tell('save')).toEqual(whole)
  disconnect()
  expect(await tell('status')).toEqual(whole)
  expect(await text(open())).toBe(html(1))
  expect(await text(open('/door/?from=home'))).toBe(html(1))
  for (const path of [...filesOf(1).page, ...filesOf(1).reader]) {
    expect(await text(request(path))).toBe(`${path} of 1`)
  }
})

test('with a connection and the version of the server on the phone, its page is used and nothing else is asked for', async () => {
  await tell('save')
  site.set('/door', reply(`${html(1)}<p>New`, 'text/html'))
  asked = []
  expect(await text(open())).toBe(`${html(1)}<p>New`)
  expect(await text(request('/assets/door-1.js'))).toBe('/assets/door-1.js of 1')
  expect(asked).toEqual(['/door'])
})

test('a new version that arrives in time is opened, and it is whole on the phone by then', async () => {
  await tell('save')
  publish(2)
  expect(await text(open())).toBe(html(2))
  disconnect()
  for (const path of filesOf(2).page) expect(await text(request(path)), path).toContain(path)
  expect(await text(open())).toBe(html(2))
})

for (const path of ['/assets/index-2.js', '/assets/door-2.js', '/door-assets.json']) {
  test(`a new version whose ${path} hangs: the saved page after 4 seconds, and the new one once it has arrived`, async () => {
    await tell('save')
    vi.useFakeTimers()
    publish(2)
    const late = deferred<void>()
    const arrive = site.get(path)!
    site.set(path, () => late.promise.then(arrive))
    asked = []
    const load = async () => {
      const page = text(open())
      const opened = vi.fn()
      void page.then(opened)
      await vi.advanceTimersByTimeAsync(3_900)
      expect(opened).not.toHaveBeenCalled()
      await vi.advanceTimersByTimeAsync(200)
      return page
    }
    expect(await load()).toBe(html(1))
    expect(await load()).toBe(html(1))
    // The browser is told to leave the worker running for what is left.
    expect(kept).toHaveBeenCalledTimes(2)
    // The files of the page that did open are still here, although it has not said yet which version it runs.
    late.resolve()
    await vi.advanceTimersByTimeAsync(100)
    expect(await text(request('/assets/door-1.js'))).toBe('/assets/door-1.js of 1')
    expect(await text(open())).toBe(html(2))
    for (const file of ['/assets/index-2.js', '/assets/door-2.js']) {
      expect(asked.filter((one) => one === file)).toHaveLength(1)
    }
    // Later nobody runs the old one.
    await vi.advanceTimersByTimeAsync(120_000)
    await tell('save')
    expect([...stored.keys()]).toEqual(['seatline-door-v2'])
  })
}

test('the text of the page hangs: the saved one', async () => {
  await tell('save')
  vi.useFakeTimers()
  site.set('/door', () => new Response(new ReadableStream(), { headers: { 'content-type': 'text/html' } }))
  const page = text(open())
  await vi.advanceTimersByTimeAsync(4_100)
  expect(await page).toBe(html(1))
})

test('a file of the new version fails: the saved page, without waiting', async () => {
  await tell('save')
  publish(2)
  site.set('/assets/door-2.js', reply('<html>', 'text/html'))
  expect(await text(open())).toBe(html(1))
})

test('a version that can never be saved is still opened: the site is not stuck on the one before', async () => {
  await tell('save')
  publish(2)
  full = (path) => path === '/assets/index-2.js'
  // Unless something else did not arrive either.
  const arrives = site.get('/assets/door-2.js')!
  site.set('/assets/door-2.js', () => Promise.reject(new TypeError('Failed to fetch')))
  expect(await text(open())).toBe(html(1))
  site.set('/assets/door-2.js', arrives)
  expect(await text(open())).toBe(html(2))
  expect([...stored.keys()]).toEqual(['seatline-door-v1'])
  full = null
  // A deployment from before the door worked offline has no list. A server that fails may have it.
  publish(3)
  for (const list of [reply('<html>', 'text/html'), reply('', 'text/html', 404)]) {
    site.set('/door-assets.json', list)
    expect(await text(open())).toBe(html(3))
  }
  site.set('/door-assets.json', reply('', 'text/html', 503))
  expect(await text(open())).toBe(html(1))
})

for (const where of ['on the phone', 'in the worker, if not even that fits']) {
  test(`a version that did not fit is remembered ${where}, and opened at once from then on`, async () => {
    await tell('save')
    vi.useFakeTimers()
    publish(2)
    full = (path) => path === '/assets/index-2.js' || (where !== 'on the phone' && !path.startsWith('/assets/'))
    // Without an ETag every try brings it whole, and that takes longer than the page is waited for.
    const file = site.get('/assets/index-2.js')!
    site.set('/assets/index-2.js', () => new Promise((resolve) => setTimeout(() => resolve(file()), 10_000)))
    const first = text(open())
    await vi.advanceTimersByTimeAsync(4_100)
    expect(await first).toBe(html(1))
    await vi.advanceTimersByTimeAsync(10_000)
    // The browser ends an idle worker, and starts it again for the next page.
    if (where === 'on the phone') start(source)
    asked = []
    expect(await text(open())).toBe(html(2))
    expect(asked).toEqual(['/door'])

    // The one before is still there for when there is no connection.
    const site2 = site
    disconnect()
    expect(await text(open())).toBe(html(1))
    // The open page tries to save it again, and there is space now.
    site = site2
    site.set('/assets/index-2.js', file)
    full = null
    expect(await tell('save')).toEqual(whole)
    await vi.advanceTimersByTimeAsync(61_000)
    await tell('save')
    expect([...stored.keys()]).toEqual(['seatline-door-v2'])
    // Another one is not taken for it.
    publish(3)
    site.set('/assets/index-3.js', () => new Promise(() => {}))
    const third = text(open())
    await vi.advanceTimersByTimeAsync(4_100)
    expect(await third).toBe(html(2))
  })
}

test('a browser that cannot read what it saved opens the page of the server', async () => {
  await tell('save')
  vi.spyOn(caches, 'keys').mockRejectedValue(new Error('broken'))
  expect(await text(open())).toBe(html(1))
  vi.restoreAllMocks()
})

test('with nothing saved, the page of the server does not wait for its files', async () => {
  site.set('/assets/index-1.js', () => new Promise(() => {}))
  expect(await text(open())).toBe(html(1))
  expect(asked).toEqual(['/door'])
})

test('an error or a notice of the host is not the door: the saved one', async () => {
  await tell('save')
  asked = []
  const answers = [
    ...[402, 403, 404, 429, 502].map((status) => reply(html(9), 'text/html', status)),
    reply('<h1>Back soon</h1>', 'text/html'),
    reply('{}', 'application/json'),
  ]
  for (const answer of answers) {
    site.set('/door', answer)
    expect(await text(open())).toBe(html(1))
  }
  expect(asked).toEqual(answers.map(() => '/door'))
})

test('with nothing saved, whatever the server answers is given as it is', async () => {
  site.set('/door', reply('<h1>Back soon</h1>', 'text/html'))
  expect(await text(open())).toBe('<h1>Back soon</h1>')
  site.set('/door', reply('no', 'text/html', 403))
  expect((await open()!).status).toBe(403)
})

test('a server that takes over 4 seconds is no answer', async () => {
  await tell('save')
  vi.useFakeTimers()
  site.set('/door', () => new Promise(() => {}))
  const page = text(open())
  const late = vi.fn()
  void page.then(late)
  await vi.advanceTimersByTimeAsync(3_900)
  expect(late).not.toHaveBeenCalled()
  await vi.advanceTimersByTimeAsync(200)
  expect(await page).toBe(html(1))
})

describe('a file of the new version that never arrives', () => {
  const gone = reply('<html>', 'text/html')
  const opened = async (times: number) => {
    const pages: string[] = []
    for (let i = 0; i < times; i++) pages.push(await text(open()))
    return pages
  }
  beforeEach(async () => {
    await tell('save')
    publish(2)
  })

  test('the host does not have it, and the page can open without it: the new one after three tries', async () => {
    site.set('/assets/reader-2.wasm', gone)
    const list = { version: 'v2', page: filesOf(2).page, reader: ['/assets/reader-1.js', '/assets/reader-2.wasm'] }
    site.set('/door-assets.json', reply(JSON.stringify(list), 'application/json'))
    expect(await opened(4)).toEqual([html(1), html(1), html(1), html(2)])
    // Also once the browser has ended the worker, and the one before still opens without a connection.
    start(source)
    expect(await opened(1)).toEqual([html(2)])
    const site2 = site
    disconnect()
    expect(await opened(1)).toEqual([html(1)])
    // Another version counts from the start, and this one is saved as soon as it is all there.
    site = site2
    site.set('/assets/reader-2.wasm', reply('here', 'application/wasm'))
    expect(await tell('save')).toEqual(whole)
    disconnect()
    expect(await opened(1)).toEqual([html(2)])
  })

  test('it is the code of the page: the one before, always, for the new one would stay blank', async () => {
    site.set('/assets/door-2.js', gone)
    expect(await opened(6)).toEqual(Array(6).fill(html(1)))
  })

  test('it is lost on the way, or the server fails: that can still be mended, so the one before', async () => {
    for (const answer of [() => Promise.reject(new TypeError('Failed to fetch')), reply('', 'text/plain', 503)]) {
      site.set('/favicon.svg', answer)
      expect(await opened(5)).toEqual(Array(5).fill(html(1)))
    }
  })
})

test('with nothing saved, the page is waited for as if there were no worker', async () => {
  vi.useFakeTimers()
  const slow = deferred<Response>()
  site.set('/door', () => slow.promise)
  const page = open()!
  await vi.advanceTimersByTimeAsync(20_000)
  slow.resolve(new Response('late'))
  expect(await (await page).text()).toBe('late')
  site.set('/door', reply('bad gateway', 'text/html', 502))
  expect((await open()!).status).toBe(502)
  disconnect()
  await expect(open()).rejects.toThrow('Failed to fetch')
})

test('it leaves alone the API, the other pages and whatever is not a file of the site', async () => {
  await tell('save')
  for (const page of ['/', '/tickets', '/doors', '/door/x', '/admin/overview']) expect(open(page)).toBeNull()
  for (const path of [
    '/api/door/tickets',
    '/hubs/occupancy',
    '/door-assets.json',
    '/door-sw.js',
    '/posters/a.webp',
    'https://api.seatline.test/api/door/screenings',
    'https://api.seatline.test/assets/index-1.js',
  ]) {
    expect(request(path), path).toBeNull()
  }
  expect(request('/assets/index-1.js', { method: 'POST' })).toBeNull()
})

const bad: [string, Answer][] = [
  ['is missing', reply('gone', 'text/javascript', 404)],
  ['is the page of the site with a 200', reply('<html>', 'text/html; charset=utf-8')],
  ['has no type', () => new Response(new Uint8Array([1]))],
  ['does not arrive', () => Promise.reject(new TypeError('Failed to fetch'))],
  [
    'comes from a redirection',
    () =>
      Object.defineProperty(new Response('x', { headers: { 'content-type': 'text/css' } }), 'redirected', {
        value: true,
      }),
  ],
]
for (const [what, answer] of bad) {
  test(`a file of the new version ${what}: the old one stays, whole`, async () => {
    await tell('save')
    publish(2)
    site.set('/assets/door-2.js', answer)
    expect(await tell('save')).toEqual(whole)
    disconnect()
    expect(await text(open())).toBe(html(1))
    for (const path of filesOf(1).page) expect(await text(request(path))).toBe(`${path} of 1`)
  })
}

test('with no version from before it says what is missing, and the next try only asks for that', async () => {
  site.set('/assets/reader-1.wasm', reply('<html>', 'text/html'))
  expect(await tell('save')).toEqual({ page: true, reader: false })
  expect(await tell('status')).toEqual({ page: false, reader: false })
  publish(1)
  site.set('/assets/door-1.js', reply('', 'text/html', 500))
  asked = []
  expect(await tell('save')).toEqual({ page: true, reader: true })
  expect(asked).toEqual(['/door-assets.json', '/door', '/favicon.svg', '/assets/reader-1.wasm'])
})

test('the page is of another version than the list, or is not the page: nothing is saved', async () => {
  for (const page of [reply(html(2), 'text/html'), reply('<h1>Sign in to the Wi-Fi</h1>', 'text/html')]) {
    site.set('/door', page)
    expect(await tell('save')).toEqual({ page: false, reader: false })
  }
  disconnect()
  await expect(open()).rejects.toThrow('Failed to fetch')
})

test('the list is not a list: what was saved stays', async () => {
  await tell('save')
  for (const list of [
    reply('<html>', 'text/html'),
    reply('{', 'application/json'),
    reply('', 'application/json', 503),
  ]) {
    site.set('/door-assets.json', list)
    expect(await tell('save')).toEqual(whole)
  }
})

test('a new version takes the place of the old one, and brings only what changed', async () => {
  await tell('save')
  publish(2)
  asked = []
  expect(await tell('save')).toEqual(whole)
  expect(asked.toSorted()).toEqual(
    ['/assets/door-2.js', '/assets/index-2.js', '/door', '/door-assets.json', '/favicon.svg'].toSorted(),
  )
  expect([...stored.keys()]).toEqual(['seatline-door-v2'])
  disconnect()
  expect(await text(open())).toBe(html(2))
  expect(await text(request('/assets/reader-1.wasm'))).toBe('/assets/reader-1.wasm of 1')
})

test('the version of a page that is still open is kept until it closes', async () => {
  await tell('save')
  publish(2)
  openPages = ['/assets/index-1.js']
  await tell('save')
  expect(await text(request('/assets/door-1.js'))).toBe('/assets/door-1.js of 1')
  disconnect()
  expect(await text(open())).toBe(html(2))
  publish(2)
  openPages = ['/assets/index-2.js']
  await tell('save')
  expect([...stored.keys()]).toEqual(['seatline-door-v2'])
})

test('no space: what was being saved is deleted and the old version stays', async () => {
  await tell('save')
  publish(2)
  for (const path of ['/assets/door-2.js', '/door', '/door-assets.json']) {
    full = (one) => one === path
    expect(await tell('save')).toEqual(whole)
    expect([...stored.keys()]).toEqual(['seatline-door-v1'])
  }
  stored.clear()
  expect(await tell('save')).toEqual({ page: false, reader: false })
  expect(stored.size).toBe(0)
})

test('what is left of a version that never ended goes away with the next one', async () => {
  site.set('/assets/door-1.js', reply('<html>', 'text/html'))
  await tell('save')
  publish(2)
  site.set('/assets/door-2.js', reply('<html>', 'text/html'))
  await tell('save')
  expect([...stored.keys()]).toEqual(['seatline-door-v2'])
})

test('a version that lost a file is not offered', async () => {
  await tell('save')
  stored.get('seatline-door-v1')!.entries.delete(at('/assets/reader-1.wasm'))
  expect(await tell('status')).toEqual({ page: false, reader: false })
  expect(await tell('save')).toEqual(whole)
})

always('the emergency worker deletes what was saved, unregisters itself and answers nothing but the page', async () => {
  start(source)
  stored.set('seatline-door-v1', new FakeCache())
  stored.set('of something else', new FakeCache())
  start(emergency)
  expect(listeners.fetch).toBeUndefined()
  let done: Promise<unknown> | undefined
  listeners.activate({ waitUntil: (work: Promise<unknown>) => (done = work) })
  await done
  expect([...stored.keys()]).toEqual(['of something else'])
  expect(unregister).toHaveBeenCalledTimes(1)
  expect(await tell('status')).toEqual({ page: false, reader: false })
  expect(await tell('save')).toEqual({ page: false, reader: false })
})
