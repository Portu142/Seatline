import { useCallback, useEffect, useRef } from 'react'

/** React Router numbers its history entries here; an entry it did not make, such as one of a `#main` link, has none. */
const entryIndex = (): number | null => (window.history.state as { idx?: number } | null)?.idx ?? null

/** Going back in the history takes no longer; past it, there was no entry to go to. */
const RESTORE_WITHIN_MS = 200

const pageOf = ({ origin, pathname, search }: URL | Location) => origin + pathname + search

/** Marks a link that takes the unsaved work with it, so following it asks nothing. */
export const KEEPS_CHANGES = { 'data-keeps-changes': '' }

/** The page's own entry in the history. */
const currentEntry = () => ({
  page: pageOf(window.location),
  href: window.location.href,
  state: window.history.state as unknown,
  index: entryIndex(),
})

/**
 * While `active`, asks before leaving the page by a link, the browser's back and forward buttons, or closing or
 * reloading the tab. A `navigate()` from code is never stopped. React Router's own `useBlocker` needs a data router,
 * which this app does not have, so this listens before the router does. `onLeave` runs when the person confirms, except
 * for closing or reloading, where the browser does not tell.
 *
 * The function returned turns the guard off for good and then runs `next`: at once, or when the history is back at this
 * page if somebody has just chosen to stay. A `navigate()` before that would change another entry.
 */
export function useLeaveGuard(active: boolean, question: string, onLeave: () => void) {
  const current = useRef({ active, question, onLeave })
  useEffect(() => {
    current.current = { active, question, onLeave }
  })
  const released = useRef(false)
  const entry = useRef<ReturnType<typeof currentEntry> | null>(null)
  /** Runs out when the history does not come back to the page. */
  const restoring = useRef<ReturnType<typeof setTimeout> | null>(null)
  const afterRestoring = useRef<(() => void) | null>(null)

  useEffect(() => {
    if (!active) return
    if (restoring.current === null) entry.current = currentEntry()
    const onBeforeUnload = (event: BeforeUnloadEvent) => {
      if (!released.current) event.preventDefault()
    }
    window.addEventListener('beforeunload', onBeforeUnload)
    return () => window.removeEventListener('beforeunload', onBeforeUnload)
  }, [active])

  // Listening does not depend on `active`: a page can stop having changes while the history is on its way back.
  useEffect(() => {
    const isOn = () => current.current.active && !released.current && entry.current !== null

    const stopRestoring = () => {
      if (restoring.current !== null) clearTimeout(restoring.current)
      restoring.current = null
    }
    const restored = () => {
      stopRestoring()
      const { page, state, href } = entry.current!
      // The numbers of the entries start again after one that is not the router's, so the jump can fall short.
      if (pageOf(window.location) !== page) window.history.pushState(state, '', href)
      afterRestoring.current?.()
      afterRestoring.current = null
    }
    const leave = () => {
      stopRestoring()
      current.current.onLeave()
    }

    const onClick = (event: MouseEvent) => {
      if (!isOn() || event.defaultPrevented || event.button !== 0) return
      if (event.metaKey || event.ctrlKey || event.shiftKey || event.altKey) return
      const link = event.target instanceof Element ? event.target.closest<HTMLAnchorElement>('a[href]') : null
      if (!link || (link.target && link.target !== '_self') || link.hasAttribute('download')) return
      if ('keepsChanges' in link.dataset) return
      const to = new URL(link.href)
      // Another site unloads the page, which asks by itself.
      if (to.origin !== window.location.origin || pageOf(to) === entry.current!.page) return
      // The router's links do nothing once the click is prevented.
      if (window.confirm(current.current.question)) leave()
      else event.preventDefault()
    }

    // The address has already changed when this event arrives. Staying means hiding it from the router and going back.
    const onPopState = (event: PopStateEvent) => {
      if (restoring.current !== null) {
        event.stopImmediatePropagation()
        restored()
        return
      }
      if (!isOn()) return
      const { page, index } = entry.current!
      if (pageOf(window.location) === page) {
        entry.current = currentEntry()
        return
      }
      const next = entryIndex()
      if (window.confirm(current.current.question)) {
        leave()
        return
      }
      event.stopImmediatePropagation()
      if (index !== null && next !== null && next !== index) {
        restoring.current = setTimeout(restored, RESTORE_WITHIN_MS)
        window.history.go(index - next)
      } else {
        restored()
      }
    }

    document.addEventListener('click', onClick, true)
    window.addEventListener('popstate', onPopState, true)
    return () => {
      stopRestoring()
      afterRestoring.current = null
      document.removeEventListener('click', onClick, true)
      window.removeEventListener('popstate', onPopState, true)
    }
  }, [])

  return useCallback((next: () => void) => {
    released.current = true
    if (restoring.current === null) next()
    else afterRestoring.current = next
  }, [])
}
