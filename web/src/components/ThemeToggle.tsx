import { useSyncExternalStore } from 'react'
import { flushSync } from 'react-dom'
import { t } from '../i18n'

type Theme = 'light' | 'dark'

const STORAGE_KEY = 'seatline-theme'
const THEME_COLOR: Record<Theme, string> = { light: '#edf1ec', dark: '#151c3d' }

function currentTheme(): Theme {
  return document.documentElement.dataset.theme === 'dark' ? 'dark' : 'light'
}

// The theme lives on <html data-theme>; every toggle reads it through this tiny store, so they never disagree.
const listeners = new Set<() => void>()
const subscribe = (listener: () => void) => {
  listeners.add(listener)
  return () => void listeners.delete(listener)
}

/** Light/dark switch. The change runs as a slow cross-fade (view transition), like the house lights dimming. */
export function ThemeToggle() {
  const theme = useSyncExternalStore(subscribe, currentTheme)
  const next: Theme = theme === 'dark' ? 'light' : 'dark'

  const apply = () => {
    document.documentElement.dataset.theme = next
    document.querySelector('meta[name="theme-color"]')?.setAttribute('content', THEME_COLOR[next])
    localStorage.setItem(STORAGE_KEY, next)
    flushSync(() => listeners.forEach((listener) => listener()))
  }

  const toggle = () => {
    if (document.startViewTransition && !document.hidden) document.startViewTransition(apply)
    else apply()
  }

  return (
    <button
      type="button"
      onClick={toggle}
      aria-label={next === 'dark' ? t.layout.switchToDark : t.layout.switchToLight}
      className="grid size-9 place-items-center rounded-full border-[1.5px] border-rule text-ink transition-colors hover:border-ink-soft"
    >
      {theme === 'dark' ? (
        <svg
          viewBox="0 0 24 24"
          className="size-[18px]"
          fill="none"
          stroke="currentColor"
          strokeWidth="2"
          aria-hidden="true"
        >
          <circle cx="12" cy="12" r="4" />
          <path d="M12 2v2M12 20v2M4.9 4.9l1.4 1.4M17.7 17.7l1.4 1.4M2 12h2M20 12h2M4.9 19.1l1.4-1.4M17.7 6.3l1.4-1.4" />
        </svg>
      ) : (
        <svg
          viewBox="0 0 24 24"
          className="size-[18px]"
          fill="none"
          stroke="currentColor"
          strokeWidth="2"
          aria-hidden="true"
        >
          <path d="M20 14.5A8 8 0 0 1 9.5 4a8 8 0 1 0 10.5 10.5z" />
        </svg>
      )}
    </button>
  )
}
