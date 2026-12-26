/** The browser's locks, shared by its tabs. Only secure pages have them. */
function browserLocks(): LockManager | undefined {
  return (globalThis.navigator as Partial<Navigator> | undefined)?.locks
}

/**
 * Runs `work` alone among all the tabs of this browser, after waiting for its turn. A browser without Web Locks, or one
 * that refuses the lock, just runs it.
 */
export async function inTurn<T>(name: string, work: () => Promise<T>): Promise<T> {
  const locks = browserLocks()
  if (!locks) return work()
  let running: Promise<T> | null = null
  try {
    return await locks.request(name, () => (running = work()))
  } catch {
    return running ?? work()
  }
}

/** When the work under way with a lock last said that it was going on. */
const beatKey = (name: string) => `${name}.since`

/**
 * Like `inTurn`, but a tab that was suspended with the lock does not keep the others waiting for ever. `work` calls
 * `beat` as it goes on; once nothing has been heard for `patienceMs`, whoever waits takes the lock away. The last beat is
 * stored, so a page that is reloaded meanwhile does not start counting again. The other tab may still wake up and go on:
 * `work` must bear that.
 */
export async function inTurnOrTake<T>(
  name: string,
  work: (beat: () => void) => Promise<T>,
  patienceMs: number,
): Promise<T> {
  const beat = () => {
    try {
      localStorage.setItem(beatKey(name), String(Date.now()))
    } catch {
      // Without space each one counts from when it began to wait.
    }
  }
  const run = () => {
    beat()
    return work(beat)
  }
  const locks = browserLocks()
  if (!locks) return run()

  const askedAt = Date.now()
  /** How long is left. A beat of the future is of a clock that was changed, and says nothing. */
  const left = () => {
    const last = Number(localStorage.getItem(beatKey(name))) || askedAt
    return (last > Date.now() ? askedAt : last) + patienceMs - Date.now()
  }
  let running: Promise<T> | null = null
  let timer: ReturnType<typeof setTimeout> | undefined
  const waiting = new AbortController()
  const start = () => {
    clearTimeout(timer)
    return (running ??= run())
  }
  const taken = new Promise<T>((resolve, reject) => {
    const look = () => {
      const ms = left()
      if (ms > 0) return void (timer = setTimeout(look, ms))
      // One at a time, so that two that wait do not take it from each other.
      void locks
        .request(`${name}.take`, { ifAvailable: true }, async (turn) => {
          if (running) return
          if (!turn || left() > 0) return void (timer = setTimeout(look, 1_000))
          await new Promise<void>((begun) => {
            waiting.abort()
            locks
              .request(name, { steal: true }, () => {
                const work = start()
                begun()
                return work
              })
              .then(resolve, (error: unknown) => (running ? running.then(resolve, reject) : reject(error)))
              .finally(begun)
          })
        })
        .catch(reject)
    }
    // The lock may be free, and then nobody is waited for.
    timer = setTimeout(look, Math.max(left(), 100))
  })
  const queued = locks
    .request(name, { signal: waiting.signal }, start)
    .catch((error: unknown) => running ?? (waiting.signal.aborted ? taken : Promise.reject(error)))
  try {
    return await Promise.race([queued, taken])
  } catch {
    return running ?? run()
  } finally {
    clearTimeout(timer)
  }
}

/** What this tab is doing under `ifFree` in a browser without Web Locks. */
const busy = new Set<string>()

async function aloneInThisTab<T>(name: string, work: () => Promise<T>): Promise<T | null> {
  if (busy.has(name)) return null
  busy.add(name)
  try {
    return await work()
  } finally {
    busy.delete(name)
  }
}

/** Who this tab found with each lock, and since when. */
const taken = new Map<string, { holders: string; since: number }>()

/** The runs of `ifFree` that have the lock now, each with a name of its own. */
async function holdersOf(locks: LockManager, name: string): Promise<string> {
  try {
    const { held = [] } = await locks.query()
    const names = held.map((lock) => lock.name ?? '').filter((held) => held.startsWith(`${name}#`))
    return names.sort().join()
  } catch {
    return ''
  }
}

/**
 * Like `inTurn`, but when another tab (or this one) is already at it, it does not wait: it answers `null`. A tab that the
 * system suspended keeps its lock and does nothing, so once this one has found the very same run at it for `patienceMs` it
 * takes the lock away. The other may still wake up and go on: `work` must do no harm when two tabs run it at once.
 */
export async function ifFree<T>(name: string, work: () => Promise<T>, patienceMs: number): Promise<T | null> {
  const locks = browserLocks()
  if (!locks) return aloneInThisTab(name, work)
  const holders = await holdersOf(locks, name)
  const before = taken.get(name)
  const same = before?.holders === holders
  const steal = same && performance.now() - before.since >= patienceMs
  let running: Promise<T> | null = null
  try {
    return await locks.request(name, steal ? { steal } : { ifAvailable: true }, (lock) => {
      if (!lock) {
        if (!same) taken.set(name, { holders, since: performance.now() })
        return null
      }
      taken.delete(name)
      // A lock that nobody waits for, only to tell this run from the next one of the same tab.
      running = inTurn(`${name}#${Math.random()}`, work)
      return running
    })
  } catch {
    // Another tab took the lock away from this one: its work goes on, and so does the wait for it.
    return running ?? aloneInThisTab(name, work)
  }
}
