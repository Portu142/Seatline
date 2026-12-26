/** What the service worker (public/door-sw.js) has of the door page. It opens without a connection only with both. */
export interface SavedPage {
  /** The page and its files. */
  page: boolean
  /** The QR reader for the browsers without one of their own. */
  reader: boolean
  /** The first try to save them has ended, well or not. */
  tried: boolean
}

export interface PageSaver {
  state(): SavedPage
  subscribe(listener: () => void): () => void
  /** Keeps the page saved until the function it returns is called. */
  start(): () => void
}

export const WORKER_URL = '/door-sw.js'
/** It also covers any address that begins like this one: the worker tells them apart. */
export const WORKER_SCOPE = '/door'

/** How often the page makes sure that it is still saved, or tries again if it is not. */
export const LOOK_EVERY_MS = 60_000
const STATUS_LIMIT_MS = 10_000
/** Registering the worker, and looking for a newer one. */
const WORKER_LIMIT_MS = 10_000
/** A saving can bring 2 MB over a slow network, after waiting for the one of another tab. */
const SAVE_LIMIT_MS = 180_000

type Saved = Pick<SavedPage, 'page' | 'reader'>
const NOTHING: Saved = { page: false, reader: false }

/** Only the built site has files to save, and only a secure page has workers. */
const browserWorkers = () => (import.meta.env.PROD ? (navigator as Partial<Navigator>).serviceWorker : undefined)

/**
 * Tells the worker which version this page runs, with a lock named after its main script that lasts until the page
 * closes, so that a newer version does not take away the files that this one has not loaded yet.
 */
function holdVersion() {
  const script = document.querySelector<HTMLScriptElement>('script[type="module"][src]')
  if (!script) return
  const name = `seatline.door-page:${new URL(script.src).pathname}`
  void (navigator as Partial<Navigator>).locks
    ?.request(name, { mode: 'shared' }, () => new Promise(() => {}))
    .catch(() => undefined)
}

/** Asks the browser not to delete what this phone keeps when it needs space. It can refuse: it is only a wish. */
async function askToKeep() {
  try {
    if (!(await navigator.storage.persisted())) await navigator.storage.persist()
  } catch {
    // An older browser cannot be asked.
  }
}

/** The outcome of `work`, or a rejection if it takes longer than `limitMs`. */
async function within<T>(limitMs: number, work: Promise<T>): Promise<T> {
  let timer: ReturnType<typeof setTimeout> | undefined
  const limit = new Promise<never>((_, reject) => {
    timer = setTimeout(() => reject(new Error('It took too long.')), limitMs)
  })
  try {
    return await Promise.race([work, limit])
  } finally {
    clearTimeout(timer)
  }
}

/** Registers the door's worker, has it save the page, and tells what is saved. */
export function createPageSaver(workers = browserWorkers): PageSaver {
  const listeners = new Set<() => void>()
  let state: SavedPage = { ...NOTHING, tried: false }
  let looking = false
  /** The next look also asks for the version the server has now. */
  let refresh = false
  let begun = false

  const publish = (saved: Saved) => {
    if (state.tried && state.page === saved.page && state.reader === saved.reader) return
    state = { ...saved, tried: true }
    listeners.forEach((listener) => listener())
  }

  /** The answer of the worker that a reload would find. Registering it again changes nothing if it is there. */
  const ask = async (type: 'status' | 'save', limitMs: number): Promise<Saved> => {
    const container = workers()
    if (!container) return NOTHING
    const registration = await within(
      WORKER_LIMIT_MS,
      container.register(WORKER_URL, { scope: WORKER_SCOPE, updateViaCache: 'none' }),
    )
    // Registering it again does not bring a newer one. Without an answer, the one there is does the work.
    if (type === 'save') await within(WORKER_LIMIT_MS, registration.update()).catch(() => undefined)
    // Not `container.ready`: it never comes for a page that was loaded at another address and moved to the door. A new
    // worker takes over at once, and could end the one before it in the middle of a saving.
    const { installing, waiting, active } = registration
    const worker = type === 'save' ? (installing ?? waiting ?? active) : (active ?? waiting ?? installing)
    if (!worker) return NOTHING
    const { port1, port2 } = new MessageChannel()
    const answer = new Promise<Saved>((resolve) => {
      port1.onmessage = ({ data }: MessageEvent<Saved>) => resolve(data)
    })
    worker.postMessage({ type }, [port2])
    return within(limitMs, answer).finally(() => port1.close())
  }

  const look = async () => {
    if (looking) return
    looking = true
    try {
      do {
        const now = await ask('status', STATUS_LIMIT_MS).catch(() => NOTHING)
        const whole = now.page && now.reader
        const save = refresh || !whole
        refresh = false
        if (whole) publish(now)
        // The browser has deleted it since the last look.
        else if (state.page && state.reader) publish(NOTHING)
        if (save) publish(await ask('save', SAVE_LIMIT_MS).catch(() => now))
      } while (refresh)
    } finally {
      looking = false
    }
  }

  return {
    state: () => state,
    subscribe: (listener) => {
      listeners.add(listener)
      return () => void listeners.delete(listener)
    },
    start: () => {
      if (!begun && workers()) {
        begun = true
        holdVersion()
        void askToKeep()
      }
      const refreshNow = () => {
        refresh = true
        void look()
      }
      const onLook = () => {
        if (!document.hidden) void look()
      }
      refreshNow()
      const timer = setInterval(onLook, LOOK_EVERY_MS)
      document.addEventListener('visibilitychange', onLook)
      window.addEventListener('online', refreshNow)
      return () => {
        clearInterval(timer)
        document.removeEventListener('visibilitychange', onLook)
        window.removeEventListener('online', refreshNow)
      }
    },
  }
}
