import { useEffect, useRef } from 'react'

/**
 * A strip that can be wider than the page keeps its current item in sight. Only the strip is scrolled: scrollIntoView
 * would move the page too. `changes` is whatever moves the current item.
 */
export function useKeepInSight<T extends HTMLElement>(current: string, changes: string) {
  const strip = useRef<T>(null)
  useEffect(() => {
    const item = strip.current?.querySelector(current)
    if (!strip.current || !item) return
    const frame = strip.current.getBoundingClientRect()
    const box = item.getBoundingClientRect()
    if (box.left < frame.left) strip.current.scrollLeft -= frame.left - box.left
    else if (box.right > frame.right) strip.current.scrollLeft += box.right - frame.right
  }, [current, changes])
  return strip
}
