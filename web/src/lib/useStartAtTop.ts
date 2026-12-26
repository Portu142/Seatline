import { useLayoutEffect } from 'react'
import { NavigationType, useLocation, useNavigationType } from 'react-router'

/** Another page starts at its top, not where the last one was left. Going back is up to the browser, which remembers. */
export function useStartAtTop(): void {
  const { pathname } = useLocation()
  const type = useNavigationType()
  useLayoutEffect(() => {
    if (type !== NavigationType.Pop) window.scrollTo(0, 0)
    // Only for another address: the type alone changes with what is noted in the history.
    // oxlint-disable-next-line react-hooks/exhaustive-deps
  }, [pathname])
}
