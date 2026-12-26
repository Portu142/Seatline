/*
 * Reopens the door page without a connection. Only the door page registers it, and it answers for that page and the
 * files of the site, never for another page or for the API.
 *
 * Each version of the site has a cache of its own: the page, its files and, written last, the list of them that the
 * build makes (see build/doorAssets.ts). A cache without its list is unfinished and is never opened as a page. File
 * names carry a hash of what is in them, so a file is right whatever the version of the page that asks for it.
 *
 * To take this worker off every phone, publish in its place one that deletes the caches and unregisters itself: a
 * browser asks the server for this file each time the door is opened.
 */
const PREFIX = 'seatline-door-'
const PAGE = '/door'
const LIST = '/door-assets.json'
const ICON = '/favicon.svg'

/** How long the page of the server is waited for when there is one saved. */
const PAGE_LIMIT_MS = 4_000
/** How long one file can take. */
const FILE_LIMIT_MS = 120_000

// Any version of this worker can serve any version of the page, so a new one takes over at once.
self.addEventListener('install', () => void self.skipWaiting())
self.addEventListener('activate', (event) => event.waitUntil(self.clients.claim()))

self.addEventListener('fetch', (event) => {
  const { request } = event
  const url = new URL(request.url)
  if (request.method !== 'GET' || url.origin !== self.location.origin) return
  if (request.mode === 'navigate') {
    if (url.pathname === PAGE || url.pathname === `${PAGE}/`) event.respondWith(openPage(request))
  } else if (url.pathname.startsWith('/assets/') || url.pathname === ICON) {
    event.respondWith(openFile(request, url.pathname))
  }
})

/** `status` and `save` are both answered with what the phone has: `{ page, reader }`. */
self.addEventListener('message', (event) => {
  const [port] = event.ports
  const work = { status, save: () => alone(save) }[event.data?.type]
  if (!port || !work) return
  event.waitUntil(
    work()
      .catch(() => ({ page: false, reader: false }))
      .then((saved) => port.postMessage(saved)),
  )
})

async function openPage(request) {
  const network = fetch(request)
  const answer = await Promise.race([
    network.catch(() => null),
    new Promise((resolve) => setTimeout(resolve, PAGE_LIMIT_MS, null)),
  ])
  if (answer && answer.status < 500) return answer
  const name = await newestWhole().catch(() => null)
  const saved = name && (await (await caches.open(name)).match(PAGE, { ignoreVary: true }))
  return saved || network
}

async function openFile(request, path) {
  const saved = await caches.match(path, { ignoreVary: true }).catch(() => null)
  return saved || fetch(request)
}

/** One tab at a time. A browser without locks has at most two savings of the same files. */
const alone = (work) => (self.navigator.locks ? self.navigator.locks.request('seatline.door-saving', work) : work())

/** The list of a version that is all here, or `null`. */
async function wholeList(name) {
  const cache = await caches.open(name)
  const response = await cache.match(LIST, { ignoreVary: true })
  if (!response) return null
  const list = await response.json()
  const here = new Set((await cache.keys()).map(({ url }) => new URL(url).pathname))
  return [PAGE, ...list.page, ...list.reader].every((path) => here.has(path)) ? list : null
}

const versions = async () => (await caches.keys()).filter((name) => name.startsWith(PREFIX))

async function newestWhole() {
  for (const name of (await versions()).reverse()) if (await wholeList(name)) return name
  return null
}

async function status() {
  const whole = (await newestWhole()) !== null
  return { page: whole, reader: whole }
}

/** Saves the version that the server has now. If it cannot be all of it, the one from before stays. */
async function save() {
  const missing = await saveVersion().catch(() => ({ page: false, reader: false }))
  const saved = await status()
  return saved.page ? saved : missing
}

async function saveVersion() {
  const answer = await download(LIST)
  const list = await answer.clone().json()
  const name = PREFIX + list.version
  if (!(await wholeList(name))) {
    const cache = await caches.open(name)
    const files = [...list.page, ...list.reader]
    try {
      const page = await download(PAGE, true)
      const used = [...(await page.clone().text()).matchAll(/(?:src|href)="(\/assets\/[^"]+)"/g)].map(
        ([, path]) => path,
      )
      // In the middle of a deployment the page can be of another version than the list.
      if (used.length === 0 || !used.every((path) => list.page.includes(path))) throw new Error('Two versions at once.')

      const results = await Promise.allSettled(files.map((path) => keep(cache, path)))
      if (results.some(({ status }) => status === 'rejected')) {
        const noSpace = results.find(({ reason }) => isFull(reason))
        if (noSpace) throw noSpace.reason
        await tidy(name, false)
        const all = (paths) => paths.every((path) => results[files.indexOf(path)].status === 'fulfilled')
        return { page: all(list.page), reader: all(list.reader) }
      }
      await cache.put(PAGE, page)
      await cache.put(LIST, answer)
    } catch (error) {
      // The files that did arrive are used by the next try, unless they take the space that the admissions need.
      if (isFull(error)) await caches.delete(name)
      throw error
    }
  }
  await tidy(name, true)
  return { page: true, reader: true }
}

const isFull = (error) => error?.name === 'QuotaExceededError'

/** Puts a file in the cache of its version, from another version that has the very same one or from the server. */
async function keep(cache, path) {
  const hashed = path.startsWith('/assets/')
  if (hashed && (await cache.match(path, { ignoreVary: true }))) return
  const before = hashed && (await caches.match(path, { ignoreVary: true }))
  await cache.put(path, before || (await download(path)))
}

/** Hosts answer the page of the site, with a 200, for a file they do not have. That is never saved as the file. */
async function download(path, page = false) {
  const controller = new AbortController()
  // It is not cleared, because the body is still to come.
  setTimeout(() => controller.abort(), FILE_LIMIT_MS)
  // `no-cache` asks the server even for what the browser has: it may have kept that page as the file.
  const response = await fetch(path, { cache: 'no-cache', signal: controller.signal })
  const type = response.headers.get('content-type') ?? ''
  if (!response.ok || response.redirected || !type || type.includes('text/html') !== page) {
    throw new Error(`${path} is not what was asked for: ${response.status} ${type}`)
  }
  return response
}

/**
 * Deletes what is left of other versions. Once the `current` one is whole that includes the whole ones, except those an
 * open page still runs (see `savedPage.ts`): the server may no longer have the files that it has not loaded yet.
 */
async function tidy(current, whole) {
  const open = await openEntries()
  for (const name of await versions()) {
    if (name === current) continue
    const list = await wholeList(name)
    if (list && (!whole || list.page.some((path) => open.has(path)))) continue
    await caches.delete(name)
  }
}

/** The main script of each open door page, which holds a lock with its name. */
async function openEntries() {
  const held = (await self.navigator.locks?.query())?.held ?? []
  const prefix = 'seatline.door-page:'
  return new Set(held.filter(({ name }) => name.startsWith(prefix)).map(({ name }) => name.slice(prefix.length)))
}
