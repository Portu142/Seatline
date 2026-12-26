import { useSyncExternalStore } from 'react'

/** What the visitor lets this site keep: `all` adds the light or dark theme to what it needs to work. */
export type StorageChoice = 'all' | 'necessary'

const CHOICE_KEY = 'seatline.storageChoice'
export const THEME_KEY = 'seatline-theme'

const listeners = new Set<() => void>()

function read(): StorageChoice | null {
  const saved = localStorage.getItem(CHOICE_KEY)
  return saved === 'all' || saved === 'necessary' ? saved : null
}

/** Keeps the theme for the next visit, only for who agreed to it. */
export function rememberTheme(theme: string): void {
  if (read() === 'all') localStorage.setItem(THEME_KEY, theme)
}

export function chooseStorage(choice: StorageChoice): void {
  localStorage.setItem(CHOICE_KEY, choice)
  if (choice === 'necessary') localStorage.removeItem(THEME_KEY)
  // The theme on screen may have been picked before answering.
  else rememberTheme(document.documentElement.dataset.theme ?? 'light')
  listeners.forEach((listener) => listener())
}

const subscribe = (listener: () => void) => {
  listeners.add(listener)
  // Answered in another tab.
  window.addEventListener('storage', listener)
  return () => {
    listeners.delete(listener)
    window.removeEventListener('storage', listener)
  }
}

/** The answer, or null while there is none. */
export const useStorageChoice = () => useSyncExternalStore(subscribe, read)
