import { useEffect, useRef } from 'react'

/** React Router numbers its history entries here; an entry it did not make, such as one of a `#main` link, has none. */
const entryIndex = (): number | null => (window.history.state as { idx?: number } | null)?.idx ?? null

/** Going back in the history takes no longer; past it, there was no entry to go to. */
const RESTORE_WITHIN_MS = 200

const pageOf = ({ origin, pathname, search }: URL | Location) => origin + pathname + search

/** Marks a link that takes the unsaved work with it, so following it asks nothing. */
export const KEEPS_CHANGES = { 'data-keeps-changes': '' }

/**
 * While `active`, asks before leaving the page by a link, the browser's back and forward buttons, or closing or
 * reloading the tab. A `navigate()` from code is never stopped. React Router's own `useBlocker` needs a data router,
 * which this app does not have, so this listens before the router does. `onLeave` runs when the person confirms, except
 * for closing or reloading, where the browser does not tell.
 */
export function useLeaveGuard(active: boolean, question: string, onLeave: () => void) {
  const leave = useRef(onLeave)
  useEffect(() => {
    leave.current = onLeave
  })

  useEffect(() => {
    if (!active) return
    const page = pageOf(window.location)
    const { href } = window.location
    let state: unknown = window.history.state
    let index = entryIndex()
    let restoring: ReturnType<typeof setTimeout> | null = null
    const putBack = () => window.history.pushState(state, '', href)

    const onClick = (event: MouseEvent) => {
      if (event.defaultPrevented || event.button !== 0) return
      if (event.metaKey || event.ctrlKey || event.shiftKey || event.altKey) return
      const link = event.target instanceof Element ? event.target.closest<HTMLAnchorElement>('a[href]') : null
      if (!link || (link.target && link.target !== '_self') || link.hasAttribute('download')) return
      if ('keepsChanges' in link.dataset) return
      const to = new URL(link.href)
      // Another site unloads the page, which asks by itself.
      if (to.origin !== window.location.origin || pageOf(to) === page) return
      // The router's links do nothing once the click is prevented.
      if (window.confirm(question)) leave.current()
      else event.preventDefault()
    }

    // The address has already changed when this event arrives. Staying means hiding it from the router and going back.
    const onPopState = (event: PopStateEvent) => {
      if (restoring !== null) {
        clearTimeout(restoring)
        restoring = null
        event.stopImmediatePropagation()
        // The numbers of the entries start again after one that is not the router's, so the jump can fall short.
        if (pageOf(window.location) !== page) putBack()
        return
      }
      const next = entryIndex()
      if (pageOf(window.location) === page) {
        index = next
        state = window.history.state
        return
      }
      if (window.confirm(question)) {
        leave.current()
        return
      }
      event.stopImmediatePropagation()
      if (index !== null && next !== null && next !== index) {
        restoring = setTimeout(() => {
          restoring = null
          putBack()
        }, RESTORE_WITHIN_MS)
        window.history.go(index - next)
      } else {
        putBack()
      }
    }

    const onBeforeUnload = (event: BeforeUnloadEvent) => event.preventDefault()

    document.addEventListener('click', onClick, true)
    window.addEventListener('popstate', onPopState, true)
    window.addEventListener('beforeunload', onBeforeUnload)
    return () => {
      document.removeEventListener('click', onClick, true)
      window.removeEventListener('popstate', onPopState, true)
      window.removeEventListener('beforeunload', onBeforeUnload)
    }
  }, [active, question])
}
