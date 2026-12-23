import { useLayoutEffect, useRef, useState, type KeyboardEvent } from 'react'

/**
 * Roving focus over a chart's marks: one tab stop per chart, arrow keys move along the series (Up and Down move a
 * whole row in a grid), Home and End jump to the ends. `active` is the mark under the pointer, or else the focused one,
 * and drives the tooltip. The pointer never moves focus, so the focus ring only follows the keyboard.
 *
 * Marks that are not in a regular grid give a function instead of a row length: the mark a key goes to, or null for a
 * key that is not theirs. A chart that changes what it draws names it in `series`: with another name the tab stop is
 * the first mark again, and takes the focus if a mark had it.
 */
export function useSeriesFocus(
  count: number,
  move: number | ((index: number, key: string) => number | null) = 1,
  series?: string,
) {
  const [current, setCurrent] = useState(0)
  const [focused, setFocused] = useState<number | null>(null)
  const [hovered, setHovered] = useState<number | null>(null)
  const marks = useRef<(SVGElement | null)[]>([])
  const [shown, setShown] = useState(series)
  if (series !== shown) {
    setShown(series)
    setCurrent(0)
    setFocused(focused === null || count === 0 ? null : 0)
    setHovered(null)
  }
  const refocus = useRef(series)
  useLayoutEffect(() => {
    if (refocus.current === series) return
    refocus.current = series
    if (focused !== null) marks.current[0]?.focus()
  }, [series, focused])

  /** A mark that is still there: the series may have got shorter. */
  const present = (index: number | null) => (index !== null && index < count ? index : null)
  const tabStop = Math.min(current, Math.max(count - 1, 0))

  function target(index: number, key: string): number | null {
    if (typeof move === 'function') return move(index, key)
    switch (key) {
      case 'ArrowRight':
        return index + 1
      case 'ArrowLeft':
        return index - 1
      case 'ArrowDown':
        return index + move
      case 'ArrowUp':
        return index - move
      case 'Home':
        return 0
      case 'End':
        return count - 1
      default:
        return null
    }
  }

  function markProps(index: number) {
    return {
      ref: (element: SVGElement | null) => {
        marks.current[index] = element
      },
      tabIndex: index === tabStop ? 0 : -1,
      'data-mark': '',
      onFocus: () => {
        setCurrent(index)
        setFocused(index)
      },
      onBlur: () => setFocused((f) => (f === index ? null : f)),
      onMouseEnter: () => setHovered(index),
      onMouseLeave: () => setHovered((h) => (h === index ? null : h)),
      onMouseDown: (event: { preventDefault: () => void }) => event.preventDefault(),
      onKeyDown: (event: KeyboardEvent) => {
        const next = target(index, event.key)
        if (next === null) return
        event.preventDefault()
        if (next < 0 || next >= count) return
        setCurrent(next)
        marks.current[next]?.focus()
      },
    }
  }

  const at = { focused: present(focused), hovered: present(hovered) }
  return { ...at, active: at.hovered ?? at.focused, markProps }
}
