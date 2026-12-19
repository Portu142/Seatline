import { useRef, useState, type KeyboardEvent } from 'react'

/**
 * Roving focus over a chart's marks: one tab stop per chart, arrow keys move along the series (Up and Down move a
 * whole row in a grid), Home and End jump to the ends. `active` is the mark under the pointer, or else the focused one,
 * and drives the tooltip. The pointer never moves focus, so the focus ring only follows the keyboard.
 */
export function useSeriesFocus(count: number, rowLength = 1) {
  const [current, setCurrent] = useState(0)
  const [focused, setFocused] = useState<number | null>(null)
  const [hovered, setHovered] = useState<number | null>(null)
  const marks = useRef<(SVGElement | null)[]>([])
  const tabStop = Math.min(current, Math.max(count - 1, 0))

  function target(index: number, key: string): number | null {
    switch (key) {
      case 'ArrowRight':
        return index + 1
      case 'ArrowLeft':
        return index - 1
      case 'ArrowDown':
        return index + rowLength
      case 'ArrowUp':
        return index - rowLength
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

  return { active: hovered ?? focused, focused, hovered, markProps }
}
