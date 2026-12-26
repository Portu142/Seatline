import { useSyncExternalStore } from 'react'

const subscribe = (listener: () => void) => {
  window.addEventListener('online', listener)
  window.addEventListener('offline', listener)
  return () => {
    window.removeEventListener('online', listener)
    window.removeEventListener('offline', listener)
  }
}

/** False when the browser knows that it has no connection. True says nothing: it may not reach the server. */
export const useOnline = () => useSyncExternalStore(subscribe, () => navigator.onLine)
