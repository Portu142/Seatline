/*
 * Reopens the door page without a connection. Only the door page registers it, and it answers for that page and the
 * files of the site, never for another page or for the API.
 *
 * Each version of the site has a cache of its own: the page, its files and, written last, the list of them that the
 * build makes (see build/doorAssets.ts). A cache without its list is unfinished and is never opened as a page. File
 * names carry a hash of what is in them, so a file is right whatever the version of the page that asks for it.
 *
 * To take this worker off every phone, publish emergency/door-sw.js in its place (see docs/deployment.md).
 */
const PREFIX = 'seatline-door-'
const PAGE = '/door'
const LIST = '/door-assets.json'
const ICON = '/favicon.svg'
/** In the cache of the version that is in use: the files of the page of a newer one that did not fit on the phone. */
const TOO_BIG = '/door-too-big.json'

/** Also there: the files of the page of a newer version that the host does not have whole, and how often it was tried. */
const LACKING = '/door-lacking.json'
/** After this many tries the newer one is opened without what it lacks, unless that is its code. */
const LACKING_TRIES = 3

/** How long the page of the server is waited for, with all its files, when there is one saved. */
const PAGE_LIMIT_MS = 4_000
/** How long one file can take. */
const FILE_LIMIT_MS = 120_000
/** How long a page that was just opened can take to say which version it runs: it restores the session before. */
const OPENING_MS = 60_000

/** When each version was last opened. */
const openedAt = new Map()

/** The same as `TOO_BIG`, for when not even that fits. */
let tooBig = null

// Any version of this worker can serve any version of the page, so a new one takes over at once.
self.addEventListener('install', () => void self.skipWaiting())
self.addEventListener('activate', (event) => event.waitUntil(self.clients.claim()))

self.addEventListener('fetch', (event) => {
  const { request } = event
  const url = new URL(request.url)
  if (request.method !== 'GET' || url.origin !== self.location.origin) return
  if (request.mode === 'navigate') {
    if (url.pathname === PAGE || url.pathname === `${PAGE}/`) event.respondWith(openPage(event))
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

/**
 * The page of the server if it comes with everything it needs, else the saved one. On weak coverage the page, which is
 * small, arrives and its files do not, and it would stay blank. An error or a notice of the host is not the door either.
 */
async function openPage(event) {
  const limit = new Promise((resolve) => setTimeout(resolve, PAGE_LIMIT_MS, null))
  const network = fetch(event.request)
  const answer = await Promise.race([network.catch(() => null), limit])
  if (answer && (await canOpen(event, answer, limit).catch(() => true))) return answer
  const name = await newestWhole().catch(() => null)
  const saved = name && (await (await caches.open(name)).match(PAGE, { ignoreVary: true }))
  if (!saved) return network
  openedAt.set(name, Date.now())
  return saved
}

/**
 * Whether the page of the server has its files on the phone, once they have been asked for if they were not. What does
 * not arrive before the `limit` goes on arriving, for the next time the door is opened.
 */
async function canOpen(event, answer, limit) {
  const before = await newestWhole()
  if (!before) return true
  const type = answer.headers.get('content-type') ?? ''
  if (!answer.ok || !type.includes('text/html')) return false
  const html = await Promise.race([answer.clone().text(), limit]).catch(() => null)
  if (html === null) return false
  const files = filesIn(html)
  if (files.length === 0) return false
  if (await isSaved(files)) return true
  // Bringing it all again would only end in the version before, each time. The page still tries, once it is open.
  if (await isTooBig(files, before)) return true
  if ((await timesLacking(files, before)) >= LACKING_TRIES) return true
  const saving = alone(saveVersion).then(
    () => null,
    (error) => error,
  )
  event.waitUntil(saving)
  const failure = await Promise.race([saving, limit])
  // Of a version that can never be saved, the saved one would stay for ever.
  return Boolean(failure?.unsavable) || isSaved(files)
}

const filesIn = (html) => [...html.matchAll(/(?:src|href)="(\/assets\/[^"]+)"/g)].map(([, path]) => path)

/** Whether a whole version has all these files, which are those of the page that is about to open. */
async function isSaved(files) {
  for (const name of await versions()) {
    const list = await wholeList(name)
    if (!list || !files.every((path) => list.page.includes(path))) continue
    openedAt.set(name, Date.now())
    return true
  }
  return false
}

const sameFiles = (files, others) => files.join() === others?.join()

async function isTooBig(files, before) {
  if (sameFiles(files, tooBig)) return true
  const noted = await (await caches.open(before)).match(TOO_BIG, { ignoreVary: true })
  return Boolean(noted) && sameFiles(files, await noted.json())
}

/** Remembers the files of a page that did not fit. What it had saved is deleted by now, so there should be some space. */
async function rememberTooBig(files) {
  tooBig = files
  const before = await newestWhole()
  if (!before) return
  const note = new Response(JSON.stringify(files), { headers: { 'content-type': 'application/json' } })
  await (await caches.open(before)).put(TOO_BIG, note)
}

async function timesLacking(files, before) {
  const noted = await (await caches.open(before)).match(LACKING, { ignoreVary: true })
  if (!noted) return 0
  const lacking = await noted.json()
  return sameFiles(files, lacking.files) ? lacking.times : 0
}

/** Counts a try in which the host did answer, but not with all the files. The page could open without those. */
async function rememberLacking(files) {
  const before = await newestWhole()
  if (!before) return
  const times = (await timesLacking(files, before)) + 1
  const note = new Response(JSON.stringify({ files, times }), { headers: { 'content-type': 'application/json' } })
  await (await caches.open(before)).put(LACKING, note)
}

async function openFile(request, path) {
  const saved = await caches.match(path, { ignoreVary: true }).catch(() => null)
  return saved || fetch(request)
}

let last = Promise.resolve()

/** One saving at a time, so that none asks for what another is bringing. Without locks, one in this worker. */
function alone(work) {
  if (self.navigator.locks) return self.navigator.locks.request('seatline.door-saving', work)
  last = last.then(work, work)
  return last
}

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
    let used = []
    try {
      const page = await download(PAGE, true)
      used = filesIn(await page.clone().text())
      // In the middle of a deployment the page can be of another version than the list.
      if (used.length === 0 || !used.every((path) => list.page.includes(path))) throw new Error('Two versions at once.')

      const results = await Promise.allSettled(files.map((path) => keep(cache, path)))
      const failures = results.filter(({ status }) => status === 'rejected').map(({ reason }) => reason)
      if (failures.length > 0) {
        const full = failures.find(isFull)
        if (full) throw failures.every(isFull) ? full : new Error('No space, and not all arrived.', { cause: full })
        const failed = files.filter((_, i) => results[i].status === 'rejected')
        const isCode = (path) => list.page.includes(path) && /\.(js|css)$/.test(path)
        if (failures.every((reason) => reason?.lacking) && !failed.some(isCode)) {
          await rememberLacking(used).catch(() => undefined)
        }
        await tidy(name, false)
        const all = (paths) => paths.every((path) => results[files.indexOf(path)].status === 'fulfilled')
        return { page: all(list.page), reader: all(list.reader) }
      }
      await cache.put(PAGE, page)
      await cache.put(LIST, answer)
    } catch (error) {
      // The files that did arrive are used by the next try, unless they take the space that the admissions need.
      if (isFull(error) || isFull(error.cause)) await caches.delete(name)
      if (!isFull(error)) throw error
      await rememberTooBig(used).catch(() => undefined)
      throw unsavable('No space.')
    }
  }
  await tidy(name, true)
  return { page: true, reader: true }
}

/** An error that trying again would not mend: everything arrived, or there is nothing to ask for. */
const unsavable = (message) => Object.assign(new Error(message), { unsavable: true })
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
  // A deployment from before the door worked offline.
  if (path === LIST && (response.status === 404 || (response.ok && type.includes('text/html')))) {
    throw unsavable('This version has no list.')
  }
  if (!response.ok || response.redirected || !type || type.includes('text/html') !== page) {
    const error = new Error(`${path} is not what was asked for: ${response.status} ${type}`)
    // A server that fails may have it later.
    throw Object.assign(error, { lacking: response.status < 500 })
  }
  return response
}

/**
 * Deletes what is left of other versions. Once the `current` one is whole that includes the whole ones, except those an
 * open page still runs (see `savedPage.ts`) or was opened just now: the server may no longer have the files that it has
 * not loaded yet.
 */
async function tidy(current, whole) {
  const open = await openEntries()
  for (const name of await versions()) {
    if (name === current) continue
    const list = await wholeList(name)
    if (list && (!whole || isOpening(name) || list.page.some((path) => open.has(path)))) continue
    await caches.delete(name)
  }
}

const isOpening = (name) => Date.now() - (openedAt.get(name) ?? -Infinity) < OPENING_MS

/** The main script of each open door page, which holds a lock with its name. */
async function openEntries() {
  const held = (await self.navigator.locks?.query())?.held ?? []
  const prefix = 'seatline.door-page:'
  return new Set(held.filter(({ name }) => name.startsWith(prefix)).map(({ name }) => name.slice(prefix.length)))
}
