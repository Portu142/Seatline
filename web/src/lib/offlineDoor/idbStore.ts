import { createDoorStore, DOOR_TABLES, type DoorStore, type DoorTransaction, type RunTransaction } from './store'
import { DoorStoreError } from './types'

export const DOOR_DATABASE = 'seatline-door'
const VERSION = 1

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
      put: (table, key, value) => settled(transaction.objectStore(table).put(value, key)),
      delete: (table, key) => settled(transaction.objectStore(table).delete(key)),
      clear: (table) => settled(transaction.objectStore(table).clear()),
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
 * upgrade the database, is opened again by the next operation.
 */
export function idbStore(name: string = DOOR_DATABASE): DoorStore {
  let connection: Promise<IDBDatabase> | null = null

  const connect = () => {
    if (connection) return connection
    const opening = openDatabase(name)
    const forget = () => {
      if (connection === opening) connection = null
    }
    connection = opening
    opening.then((db) => {
      db.onclose = forget
      db.onversionchange = () => {
        forget()
        db.close()
      }
    }, forget)
    return opening
  }

  const begin = async (mode: IDBTransactionMode) => {
    const start = (db: IDBDatabase) =>
      // Strict: complete means written to the disk, not only handed to the system, in case the battery dies.
      db.transaction([...DOOR_TABLES], mode, { durability: 'strict' })
    const opened = connect()
    try {
      return { transaction: start(await opened), opened }
    } catch (error) {
      // The connection was closed before anything began, so it is safe to try once more with another one.
      if (!(error instanceof DOMException) || error.name !== 'InvalidStateError') throw error
      if (connection === opened) connection = null
      const reopened = connect()
      return { transaction: start(await reopened), opened: reopened }
    }
  }

  const run: RunTransaction = async (mode, work) => {
    if (!globalThis.indexedDB || !globalThis.crypto?.subtle) {
      throw new DoorStoreError('This page cannot keep the door list: it is not secure or the browser has no IndexedDB.')
    }
    let used: Awaited<ReturnType<typeof begin>> | null = null
    try {
      used = await begin(mode)
      return await transact(used.transaction, work)
    } catch (error) {
      // The connection may be broken without having said so (Safari, back from the background): use another one next.
      if (used && connection === used.opened) connection = null
      used?.transaction.db.close()
      throw new DoorStoreError('The door list could not be read or stored on this phone.', error)
    }
  }

  return createDoorStore(run)
}
