import { createDoorStore, DOOR_TABLES, type DoorStore, type DoorTable, type RunTransaction } from './store'
import { DoorStoreError } from './types'

type Tables = Record<DoorTable, Map<string, unknown>>

/**
 * The door's store in memory, for tests: the same rules as the real one and nothing kept. Like IndexedDB, it runs one
 * transaction at a time, copies what goes in and out, refuses to write in a read-only one, undoes the one that fails and
 * rejects with a `DoorStoreError`. `run` lets tests look at the tables.
 */
export function memoryStore(): DoorStore & { run: RunTransaction } {
  let tables = Object.fromEntries(DOOR_TABLES.map((table) => [table, new Map()])) as Tables
  let last: Promise<unknown> = Promise.resolve()

  const run: RunTransaction = (mode, work) => {
    const result = last.then(async () => {
      const draft = Object.fromEntries(DOOR_TABLES.map((table) => [table, new Map(tables[table])])) as Tables
      const writable = () => {
        if (mode === 'readonly') throw new Error('The transaction is read-only.')
        return draft
      }
      const value = await work({
        get: async <T>(table: DoorTable, key: string) => structuredClone(draft[table].get(key)) as T | undefined,
        getAll: async <T>(table: DoorTable) => structuredClone([...draft[table].values()]) as T[],
        getAllKeys: async (table) => [...draft[table].keys()],
        put: async (table, key, value) => writable()[table].set(key, structuredClone(value)),
        delete: async (table, key) => writable()[table].delete(key),
      })
      tables = draft
      return value
    })
    last = result.catch(() => undefined)
    return result.catch((error: unknown) => {
      throw new DoorStoreError('The transaction failed.', error)
    })
  }

  return { ...createDoorStore(run), run }
}
