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
  let started = false
  try {
    return await locks.request(name, () => {
      started = true
      return work()
    })
  } catch (error) {
    if (started) throw error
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

/** Like `inTurn`, but when another tab (or this one) is already at it, it does not wait: it answers `null`. */
export async function ifFree<T>(name: string, work: () => Promise<T>): Promise<T | null> {
  const locks = browserLocks()
  if (!locks) return aloneInThisTab(name, work)
  let started = false
  try {
    return await locks.request(name, { ifAvailable: true }, (lock) => {
      started = true
      return lock ? work() : null
    })
  } catch (error) {
    if (started) throw error
    return aloneInThisTab(name, work)
  }
}
