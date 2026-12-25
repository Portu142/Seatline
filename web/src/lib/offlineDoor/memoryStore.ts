import { createDoorStore, DOOR_TABLES, type DoorStore, type DoorTable, type RunTransaction } from './store'

type Tables = Record<DoorTable, Map<string, unknown>>

/**
 * The door's store in memory, for tests: the same rules as the real one and nothing kept. Like IndexedDB, it runs one
 * transaction at a time, copies what goes in and out, and undoes the one that fails. `run` lets tests look at the
 * tables.
 */
export function memoryStore(): DoorStore & { run: RunTransaction } {
  let tables = Object.fromEntries(DOOR_TABLES.map((table) => [table, new Map()])) as Tables
  let last: Promise<unknown> = Promise.resolve()

  const run: RunTransaction = (_mode, work) => {
    const result = last.then(async () => {
      const draft = Object.fromEntries(DOOR_TABLES.map((table) => [table, new Map(tables[table])])) as Tables
      const value = await work({
        get: async <T>(table: DoorTable, key: string) => structuredClone(draft[table].get(key)) as T | undefined,
        getAll: async <T>(table: DoorTable) => structuredClone([...draft[table].values()]) as T[],
        put: async (table, key, value) => draft[table].set(key, structuredClone(value)),
        delete: async (table, key) => draft[table].delete(key),
        clear: async (table) => draft[table].clear(),
      })
      tables = draft
      return value
    })
    last = result.catch(() => undefined)
    return result
  }

  return { ...createDoorStore(run), run }
}
