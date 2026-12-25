/** The browser's locks, shared by its tabs. Only secure pages have them. */
function browserLocks(): LockManager | undefined {
  return (globalThis.navigator as Partial<Navigator> | undefined)?.locks
}

/**
 * Runs `work` alone among all the tabs of this browser, after waiting for its turn. If `signal` aborts during the wait it
 * rejects and `work` never runs; once running, the signal is the business of `work`. A browser without Web Locks, or one
 * that refuses the lock, just runs it.
 */
export async function inTurn<T>(name: string, work: () => Promise<T>, signal: AbortSignal): Promise<T> {
  const locks = browserLocks()
  if (!locks) return work()
  let running: Promise<T> | null = null
  try {
    return await locks.request(name, { signal }, () => (running = work()))
  } catch (error) {
    if (running) return running
    if (signal.aborted) throw error
    return work()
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

/** Since when this tab finds each lock taken. */
const takenSince = new Map<string, number>()

/**
 * Like `inTurn`, but when another tab (or this one) is already at it, it does not wait: it answers `null`. A tab that the
 * system suspended keeps its lock and does nothing, so once this one has found it taken for `patienceMs` it takes it
 * away. The other may still wake up and go on: `work` must do no harm when two tabs run it at once.
 */
export async function ifFree<T>(name: string, work: () => Promise<T>, patienceMs: number): Promise<T | null> {
  const locks = browserLocks()
  if (!locks) return aloneInThisTab(name, work)
  const since = takenSince.get(name)
  const steal = since !== undefined && performance.now() - since >= patienceMs
  let running: Promise<T> | null = null
  try {
    return await locks.request(name, steal ? { steal } : { ifAvailable: true }, (lock) => {
      if (!lock) {
        if (since === undefined) takenSince.set(name, performance.now())
        return null
      }
      takenSince.delete(name)
      running = work()
      return running
    })
  } catch {
    // Another tab took the lock away from this one: its work goes on, and so does the wait for it.
    if (running) return running
    return aloneInThisTab(name, work)
  }
}
