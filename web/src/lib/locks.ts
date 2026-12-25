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
