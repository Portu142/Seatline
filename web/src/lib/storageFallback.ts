/** What `localStorage` does, for as long as the page is open. */
export function memoryStorage(): Storage {
  const kept = new Map<string, string>()
  return {
    get length() {
      return kept.size
    },
    key: (index) => [...kept.keys()][index] ?? null,
    getItem: (key) => kept.get(key) ?? null,
    setItem: (key, value) => void kept.set(key, String(value)),
    removeItem: (key) => void kept.delete(key),
    clear: () => kept.clear(),
  }
}

/**
 * A browser told to block cookies throws at the mere mention of its storage. The site works without it, except that it
 * forgets everything when it closes. main.tsx imports this before anything that reads the storage.
 */
export function mendStorage(target: Window): void {
  for (const name of ['localStorage', 'sessionStorage'] as const) {
    try {
      void target[name]
    } catch {
      Object.defineProperty(target, name, { value: memoryStorage(), configurable: true })
    }
  }
}

if (typeof window !== 'undefined') mendStorage(window)
