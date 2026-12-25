import { DOOR_DATABASE } from './phone'
import { createDoorStore, DOOR_TABLES, type DoorStore, type DoorTransaction, type RunTransaction } from './store'
import { DoorStoreError } from './types'

export { DOOR_DATABASE }
const VERSION = 1

/** Opening takes milliseconds, but it can hang (Safari does at times), and the queue at the door cannot wait for it. */
export const OPEN_LIMIT_MS = 2_000
/** An opening still pending after this time is given up for another one. Until then it can still succeed. */
export const REOPEN_AFTER_MS = 10_000

interface Connection {
  opening: Promise<IDBDatabase>
  startedAt: number
  open: boolean
}

function settled<T>(request: IDBRequest<T>): Promise<T> {
  return new Promise((resolve, reject) => {
    request.onsuccess = () => resolve(request.result)
    request.onerror = () => reject(request.error)
  })
}

function openDatabase(name: string): Promise<IDBDatabase> {
  return new Promise((resolve, reject) => {
    const request = indexedDB.open(name, VERSION)
    request.onupgradeneeded = () => {
      for (const table of DOOR_TABLES) request.result.createObjectStore(table)
    }
    request.onsuccess = () => resolve(request.result)
    request.onerror = () => reject(request.error)
    // Another tab keeps an older version open. It is told to close it (see `connect`), so this is not expected.
    request.onblocked = () => {
      request.onsuccess = () => request.result.close()
      reject(new Error('Another tab keeps an older version of the database open.'))
    }
  })
}

/** Runs `work` in a transaction. It succeeds only with the `complete` event: until then nothing is sure to be stored. */
function transact<T>(transaction: IDBTransaction, work: (transaction: DoorTransaction) => Promise<T>): Promise<T> {
  return new Promise((resolve, reject) => {
    let done: { value: T } | null = null
    let failure: unknown = null
    transaction.oncomplete = () =>
      done ? resolve(done.value) : reject(failure ?? new Error('The transaction ended before its work did.'))
    transaction.onabort = () => reject(failure ?? transaction.error ?? new Error('The transaction was aborted.'))

    work({
      get: (table, key) => settled(transaction.objectStore(table).get(key)),
      getAll: (table) => settled(transaction.objectStore(table).getAll()),
      getAllKeys: async (table) => (await settled(transaction.objectStore(table).getAllKeys())) as string[],
      put: (table, key, value) => settled(transaction.objectStore(table).put(value, key)),
      delete: (table, key) => settled(transaction.objectStore(table).delete(key)),
    }).then(
      (value) => {
        done = { value }
      },
      (error: unknown) => {
        failure = error
        try {
          transaction.abort()
        } catch {
          // Already over: its own event has rejected, or is about to.
        }
      },
    )
  })
}

/**
 * The door's store in IndexedDB. Without it, or on a page that is not secure (where codes cannot be hashed), every
 * operation rejects with a `DoorStoreError`. A connection that the browser closes, or that is closed to let another tab
 * upgrade the database, is opened again by the next operation. While an opening hangs, only the first operations wait for
 * it, and no longer than `OPEN_LIMIT_MS` from its start: the others reject at once.
 */
export function idbStore(name: string = DOOR_DATABASE): DoorStore {
  let connection: Connection | null = null

  const connect = (): Connection => {
    if (connection && (connection.open || performance.now() - connection.startedAt < REOPEN_AFTER_MS)) return connection
    const current: Connection = { opening: openDatabase(name), startedAt: performance.now(), open: false }
    const forget = () => {
      if (connection === current) connection = null
    }
    connection = current
    current.opening.then((db) => {
      current.open = true
      // It hung for so long that another one took its place.
      if (connection !== current) return db.close()
      db.onclose = forget
      db.onversionchange = () => {
        forget()
        db.close()
      }
    }, forget)
    return current
  }

  const databaseOf = async ({ opening, startedAt, open }: Connection): Promise<IDBDatabase> => {
    if (open) return opening
    let timer: ReturnType<typeof setTimeout> | undefined
    const limit = new Promise<never>((_, reject) => {
      const left = Math.max(0, startedAt + OPEN_LIMIT_MS - performance.now())
      timer = setTimeout(() => reject(new Error('The database takes too long to open.')), left)
    })
    return Promise.race([opening, limit]).finally(() => clearTimeout(timer))
  }

  const begin = async (mode: IDBTransactionMode) => {
    const start = (db: IDBDatabase) =>
      // Strict: complete means written to the disk, not only handed to the system, in case the battery dies.
      db.transaction([...DOOR_TABLES], mode, { durability: 'strict' })
    const used = connect()
    try {
      return { transaction: start(await databaseOf(used)), used }
    } catch (error) {
      // The connection was closed before anything began, so it is safe to try once more with another one.
      if (!(error instanceof DOMException) || error.name !== 'InvalidStateError') throw error
      if (connection === used) connection = null
      const again = connect()
      return { transaction: start(await databaseOf(again)), used: again }
    }
  }

  const run: RunTransaction = async (mode, work) => {
    if (!globalThis.indexedDB || !globalThis.crypto?.subtle) {
      const why = 'This page cannot keep the door list: it is not secure or the browser has no IndexedDB.'
      throw new DoorStoreError(why, undefined, true)
    }
    let begun: Awaited<ReturnType<typeof begin>> | null = null
    try {
      begun = await begin(mode)
      return await transact(begun.transaction, work)
    } catch (error) {
      // The connection may be broken without having said so (Safari, back from the background): use another one next.
      if (begun && connection === begun.used) connection = null
      begun?.transaction.db.close()
      throw new DoorStoreError('The door list could not be read or stored on this phone.', error)
    }
  }

  return createDoorStore(run)
}
