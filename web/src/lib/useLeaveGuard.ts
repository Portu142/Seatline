import { useEffect } from 'react'

/** React Router numbers its history entries here; an entry it did not make, such as one of a `#main` link, has none. */
const entryIndex = (): number | null => (window.history.state as { idx?: number } | null)?.idx ?? null

const pageOf = ({ origin, pathname, search }: URL | Location) => origin + pathname + search

/** Marks a link that takes the unsaved work with it, so following it asks nothing. */
export const KEEPS_CHANGES = { 'data-keeps-changes': '' }

/**
 * While `active`, asks before leaving the page by a link, the browser's back and forward buttons, or closing or
 * reloading the tab. A `navigate()` from code is never stopped. React Router's own `useBlocker` needs a data router,
 * which this app does not have, so this listens before the router does.
 */
export function useLeaveGuard(active: boolean, question: string) {
  useEffect(() => {
    if (!active) return
    const page = pageOf(window.location)
    const { href } = window.location
    let state: unknown = window.history.state
    let index = entryIndex()
    let restoring = false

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
      if (!window.confirm(question)) event.preventDefault()
    }

    // The address has already changed when this event arrives. Staying means hiding it from the router and going back.
    const onPopState = (event: PopStateEvent) => {
      if (restoring) {
        restoring = false
        event.stopImmediatePropagation()
        return
      }
      const next = entryIndex()
      if (pageOf(window.location) === page) {
        index = next
        state = window.history.state
        return
      }
      if (window.confirm(question)) return
      event.stopImmediatePropagation()
      if (index !== null && next !== null && next !== index) {
        restoring = true
        window.history.go(index - next)
      } else {
        window.history.pushState(state, '', href)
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
