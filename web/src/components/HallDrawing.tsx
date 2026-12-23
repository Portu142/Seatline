import { useLayoutEffect, useRef, useState, type CSSProperties, type ReactNode, type SVGProps } from 'react'
import { t } from '../i18n'
import { LABEL, SIZE, type LayoutRow, type PlanLayout, type PlanSeat } from '../lib/hallPlan'

/** The width that fills the box: Hall 1's. A narrower hall takes its share, so its seats are the size of Hall 1's. */
const FULL_WIDTH = 446

/** From the `sm` breakpoint the drawing shrinks to its box, but no further than 24 px from one seat to the next. */
const SMALLEST_SCALE = 1.2

interface HallDrawingProps extends SVGProps<SVGSVGElement> {
  layout: PlanLayout
  /** Names the scrolling box and makes it a tab stop while it scrolls: for a map with nothing to focus inside. */
  scrollLabel?: string
  /** The rows of seats. */
  children: ReactNode
}

/** The screen and the frame of a hall's map. A hall wider than its box scrolls sideways and starts at its middle. */
export function HallDrawing({ layout, scrollLabel, children, ...svg }: HallDrawingProps) {
  const { width, height, minWidth } = layout
  const scroller = useRef<HTMLDivElement>(null)
  const [wider, setWider] = useState(false)

  // Plain assignment is an instant jump, so there is no motion to suppress for prefers-reduced-motion.
  useLayoutEffect(() => {
    const box = scroller.current
    if (!box) return
    let centred = false
    const measure = () => {
      // Without a size yet: inside a dialog that opens after its content is drawn.
      if (box.clientWidth === 0) return
      const hidden = box.scrollWidth - box.clientWidth
      setWider(hidden > 0)
      if (!centred) box.scrollLeft = Math.max(0, hidden / 2)
      centred = true
    }
    measure()
    if (typeof ResizeObserver === 'undefined') return
    const observer = new ResizeObserver(measure)
    observer.observe(box)
    // The plan being drawn in the editor grows inside a box that stays as it is.
    if (box.firstElementChild) observer.observe(box.firstElementChild)
    return () => observer.disconnect()
  }, [])

  return (
    <>
      {wider && <ScrollHint />}
      <div
        ref={scroller}
        {...(wider && scrollLabel ? { tabIndex: 0, role: 'region', 'aria-label': scrollLabel } : {})}
        className="-mx-4 overflow-x-auto px-4 pb-2 sm:mx-0 sm:px-0"
      >
        <svg
          viewBox={`0 0 ${width} ${height}`}
          className="mx-auto w-full min-w-(--phone-width) sm:min-w-(--smallest-width)"
          style={
            {
              '--phone-width': `${minWidth}px`,
              '--smallest-width': `${width * SMALLEST_SCALE}px`,
              maxWidth: `${(width / FULL_WIDTH) * 100}%`,
            } as CSSProperties
          }
          {...svg}
        >
          <HallScreen width={width} />
          {children}
        </svg>
      </div>
    </>
  )
}

/** Says that a hall's map is wider than its box. */
export function ScrollHint() {
  return <p className="mb-2 text-xs text-ink-soft">{t.screening.scrollHint}</p>
}

/** The screen at the front of a hall's map, in the units of the plan. */
export function HallScreen({ width }: { width: number }) {
  return (
    <g aria-hidden="true">
      <path
        d={`M${LABEL + 8} 22 Q${width / 2} 2 ${width - LABEL - 8} 22`}
        stroke="currentColor"
        strokeWidth="2.5"
        fill="none"
        strokeLinecap="round"
      />
      <text x={width / 2} y="34" textAnchor="middle" fontSize="9" fill="var(--ink-soft)">
        {t.screening.screen}
      </text>
    </g>
  )
}

/** A row's letter, on both sides of the hall. */
export function RowLetters({ row, width }: { row: LayoutRow<PlanSeat>; width: number }) {
  return [LABEL / 2, width - LABEL / 2].map((x) => (
    <text
      key={x}
      x={x}
      y={row.y + SIZE - 4}
      textAnchor="middle"
      fontSize="10"
      fontWeight="700"
      fill="var(--ink-soft)"
      aria-hidden="true"
    >
      {row.row}
    </text>
  ))
}
