import { useLayoutEffect, useRef, useState, type ReactNode } from 'react'
import { t } from '../../i18n'

/** Width the charts draw at before the container is measured (and in tests, where nothing has a size). */
const FALLBACK_WIDTH = 640

/** The figures of the mark under the pointer or keyboard focus, anchored at (x, y) in the chart's own pixels. */
export interface ChartTooltip {
  x: number
  y: number
  /** The first line names the mark (a day, a film, a slot); the others are "label value" pairs. */
  lines: string[]
}

export interface ChartTable {
  head: string[]
  rows: string[][]
  /** How many leading columns are labels (left-aligned); the rest are figures. */
  labelColumns?: number
}

interface ChartFrameProps {
  title: string
  /** The one-line answer to the title; also the chart's accessible name. */
  summary: string
  legend?: ReactNode
  table: ChartTable
  /** The tooltip for the active mark, if any, at the width the chart is drawn. */
  tooltip: (width: number) => ChartTooltip | null
  /** Below this width the chart keeps its size and scrolls sideways inside the frame. */
  minWidth?: number
  /** Draws the chart at the given width in pixels, so its text stays at its real size on any screen. */
  children: (width: number) => ReactNode
}

const LINE_HEIGHT = 18
const TOOLTIP_PADDING = 14

/** Places the tooltip above its anchor, or below it when there is no room, and keeps it inside the chart. */
function tooltipStyle(tip: ChartTooltip, width: number) {
  const height = tip.lines.length * LINE_HEIGHT + TOOLTIP_PADDING
  const below = tip.y - height - 8 < 0
  const tx = tip.x < width / 3 ? '-12px' : tip.x > (width * 2) / 3 ? 'calc(-100% + 12px)' : '-50%'
  return {
    left: tip.x,
    top: below ? tip.y + 8 : tip.y - 8,
    transform: `translate(${tx}, ${below ? '0' : '-100%'})`,
  }
}

/** A chart's title, summary, legend, drawing, tooltip and its "View data" table. */
export function ChartFrame({ title, summary, legend, table, tooltip, minWidth = 0, children }: ChartFrameProps) {
  const box = useRef<HTMLDivElement>(null)
  const [available, setAvailable] = useState(FALLBACK_WIDTH)

  useLayoutEffect(() => {
    const element = box.current
    if (!element) return
    const read = () => {
      const width = Math.floor(element.clientWidth)
      if (width > 0) setAvailable(width)
    }
    read()
    if (typeof ResizeObserver === 'undefined') return
    const observer = new ResizeObserver(read)
    observer.observe(element)
    return () => observer.disconnect()
  }, [])

  const width = Math.max(available, minWidth)
  const labels = table.labelColumns ?? 1
  const tip = tooltip(width)
  const announcement = tip?.lines.join(', ') ?? ''

  return (
    <figure className="min-w-0 border-t-2 border-ink pt-3">
      <h3 className="text-lg leading-snug font-bold text-balance">{title}</h3>
      <p data-summary className="mt-1 text-sm text-ink-soft">
        {summary}
      </p>
      {legend && <div className="mt-3 flex flex-wrap items-center gap-x-5 gap-y-1 text-xs text-ink-soft">{legend}</div>}

      <div ref={box} className={`mt-4 ${width > available ? 'overflow-x-auto' : ''}`}>
        <div className="relative" style={{ width }}>
          {children(width)}
          {tip && (
            <div
              data-tooltip
              aria-hidden="true"
              className="pointer-events-none absolute z-10 max-w-56 rounded-sm bg-ink px-2.5 py-1.5 text-xs/[18px] text-paper tabular-nums"
              style={tooltipStyle(tip, width)}
            >
              {tip.lines.map((line, i) => (
                <p key={i} className={i === 0 ? 'font-bold' : 'whitespace-nowrap'}>
                  {line}
                </p>
              ))}
            </div>
          )}
        </div>
      </div>
      <p aria-live="polite" className="sr-only">
        {announcement}
      </p>

      <details className="mt-3 text-sm">
        <summary className="w-fit cursor-pointer py-1 font-semibold text-ink-soft transition-colors duration-150 hover:text-ink">
          {t.overview.viewData}
        </summary>
        <div className="mt-2 overflow-x-auto">
          <table className="w-full text-left tabular-nums">
            <thead className="text-ink-soft">
              <tr className="border-b border-rule">
                {table.head.map((cell, i) => (
                  <th key={cell} scope="col" className={`py-1.5 pr-4 font-medium ${i >= labels ? 'text-right' : ''}`}>
                    {cell}
                  </th>
                ))}
              </tr>
            </thead>
            <tbody>
              {table.rows.map((row, r) => (
                <tr key={r} className="border-b border-rule last:border-0">
                  {row.map((cell, i) =>
                    i === 0 ? (
                      <th key={i} scope="row" className="py-1.5 pr-4 font-medium">
                        {cell}
                      </th>
                    ) : (
                      <td key={i} className={`py-1.5 pr-4 whitespace-nowrap ${i >= labels ? 'text-right' : ''}`}>
                        {cell}
                      </td>
                    ),
                  )}
                </tr>
              ))}
            </tbody>
          </table>
        </div>
      </details>
    </figure>
  )
}
