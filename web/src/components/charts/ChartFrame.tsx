import { useLayoutEffect, useRef, useState, type FocusEvent, type ReactNode, type RefObject } from 'react'
import { t } from '../../i18n'
import { ScrollHint } from '../HallDrawing'
import { TOOLTIP_GAP, tooltipHeight } from './tooltip'

/** Width the charts draw at before the container is measured (and in tests, where nothing has a size). */
const FALLBACK_WIDTH = 640

/** The figures of the mark under the pointer or keyboard focus, anchored at (x, y) in the chart's own pixels. */
export interface ChartTooltip {
  x: number
  y: number
  /** Where the mark ends: a tooltip with no room above goes below this instead of over the mark. */
  bottom?: number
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
  /** What chooses the data of this chart alone, under the summary. */
  controls?: ReactNode
  legend?: ReactNode
  table: ChartTable
  /** The tooltip for the active mark, if any, at the width the chart is drawn. */
  tooltip: (width: number) => ChartTooltip | null
  /** Below this width the chart keeps its size and scrolls sideways inside the frame. */
  minWidth?: number
  /**
   * Names what is drawn, in a hall's map that starts scrolled to its middle, once for each name. Its tooltip and the
   * mark with the focus stay inside the part that shows, and it says that it scrolls.
   */
  centredFor?: string
  /** Shown in place of the summary, the legend, the drawing and the table: there is nothing to draw. */
  instead?: ReactNode
  /** Says the active mark aloud. A chart whose marks have a role and a name of their own turns it off. */
  announces?: boolean
  /** Draws the chart at the given width in pixels, so its text stays at its real size on any screen. */
  children: (width: number) => ReactNode
}

/** Between a focused mark and the edge of the box, in pixels: its focus ring is a little wider than the mark. */
const FOCUS_ROOM = 8

const TOOLTIP =
  'pointer-events-none absolute z-10 max-w-56 rounded-sm bg-ink px-2.5 py-1.5 text-xs/[18px] text-paper tabular-nums'

/** Where the tooltip goes: above its mark, or below it when there is no room. */
function tooltipTop(tip: ChartTooltip) {
  const below = tip.y - tooltipHeight(tip.lines.length) - TOOLTIP_GAP < 0
  return {
    top: below ? (tip.bottom ?? tip.y) + TOOLTIP_GAP : tip.y - TOOLTIP_GAP,
    ty: below ? '0' : '-100%',
  }
}

/** Places the tooltip above or below its anchor and keeps it inside the chart. */
function tooltipStyle(tip: ChartTooltip, width: number) {
  const { top, ty } = tooltipTop(tip)
  const tx = tip.x < width / 3 ? '-12px' : tip.x > (width * 2) / 3 ? 'calc(-100% + 12px)' : '-50%'
  return { left: tip.x, top, transform: `translate(${tx}, ${ty})` }
}

function TooltipLines({ lines }: { lines: string[] }) {
  return lines.map((line, i) => (
    <p key={i} className={i === 0 ? 'font-bold' : 'whitespace-nowrap'}>
      {line}
    </p>
  ))
}

/** A tooltip centred on its mark and moved sideways as far as it takes to stay in the part of the box that shows. */
function TooltipInView({ tip, box }: { tip: ChartTooltip; box: RefObject<HTMLDivElement | null> }) {
  const element = useRef<HTMLDivElement>(null)
  const { top, ty } = tooltipTop(tip)

  // On every render: the text, and so its width, may have changed.
  useLayoutEffect(() => {
    const scroller = box.current
    const tooltip = element.current
    if (!scroller || !tooltip) return
    const place = () => {
      const from = scroller.scrollLeft
      const to = from + scroller.clientWidth - tooltip.offsetWidth
      tooltip.style.left = `${Math.max(from, Math.min(tip.x - tooltip.offsetWidth / 2, to))}px`
    }
    place()
    scroller.addEventListener('scroll', place)
    return () => scroller.removeEventListener('scroll', place)
  })

  return (
    <div
      ref={element}
      data-tooltip
      aria-hidden="true"
      className={`${TOOLTIP} w-max`}
      style={{ top, transform: `translateY(${ty})` }}
    >
      <TooltipLines lines={tip.lines} />
    </div>
  )
}

/** A chart's title, summary, legend, drawing, tooltip and its "View data" table. */
export function ChartFrame({
  title,
  summary,
  controls,
  legend,
  table,
  tooltip,
  minWidth = 0,
  centredFor,
  instead,
  announces = true,
  children,
}: ChartFrameProps) {
  const box = useRef<HTMLDivElement>(null)
  const [available, setAvailable] = useState(FALLBACK_WIDTH)

  const drawn = !instead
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
  }, [drawn])

  const width = Math.max(available, minWidth)
  const scrolls = width > available
  const isMap = centredFor !== undefined

  const centred = useRef<string>(undefined)
  useLayoutEffect(() => {
    const element = box.current
    if (!element || !scrolls) {
      // The box is gone or at rest, so its position is lost: the next time it scrolls it starts at the middle again.
      centred.current = undefined
      return
    }
    if (centredFor === undefined || centred.current === centredFor) return
    // The render before the box is measured: `available` is still a guess.
    if (Math.floor(element.clientWidth) !== available) return
    element.scrollLeft = (width - available) / 2
    centred.current = centredFor
  }, [centredFor, scrolls, drawn, width, available])

  // The browser scrolls to a focused mark only when it is wholly hidden, so one cut by the edge would stay cut.
  const showWhole = (event: FocusEvent<HTMLElement>) => {
    const mark = event.target.getBoundingClientRect()
    const view = event.currentTarget.getBoundingClientRect()
    const before = mark.left - FOCUS_ROOM - view.left
    const after = mark.right + FOCUS_ROOM - view.right
    if (before < 0) event.currentTarget.scrollLeft += before
    else if (after > 0) event.currentTarget.scrollLeft += after
  }

  const labels = table.labelColumns ?? 1
  const tip = instead ? null : tooltip(width)
  const announcement = tip?.lines.join(', ') ?? ''

  return (
    <figure className="min-w-0 border-t-2 border-ink pt-3">
      <h3 className="text-lg leading-snug font-bold text-balance">{title}</h3>
      {drawn && (
        <p data-summary className="mt-1 text-sm text-ink-soft">
          {summary}
        </p>
      )}
      {controls && <div className="mt-3">{controls}</div>}
      {instead && <div className="mt-4">{instead}</div>}
      {drawn && legend && (
        <div className="mt-3 flex flex-wrap items-center gap-x-5 gap-y-1 text-xs text-ink-soft">{legend}</div>
      )}

      {drawn && (
        <>
          {isMap && scrolls && (
            <div className="mt-4">
              <ScrollHint />
            </div>
          )}
          <div
            ref={box}
            className={`${isMap && scrolls ? '' : 'mt-4'} ${scrolls ? 'overflow-x-auto' : ''}`}
            onFocus={isMap && scrolls ? showWhole : undefined}
          >
            {/* With reduced motion every change is a 1 ms transition, so a new width would not be there yet when the
                effect above scrolls to its middle. */}
            <div className={`relative ${isMap ? 'transition-none' : ''}`.trim()} style={{ width }}>
              {children(width)}
              {tip &&
                (!isMap ? (
                  <div data-tooltip aria-hidden="true" className={TOOLTIP} style={tooltipStyle(tip, width)}>
                    <TooltipLines lines={tip.lines} />
                  </div>
                ) : (
                  <TooltipInView tip={tip} box={box} />
                ))}
            </div>
          </div>
          {announces && (
            <p aria-live="polite" className="sr-only">
              {announcement}
            </p>
          )}

          <details className="mt-3 text-sm">
            <summary className="w-fit cursor-pointer py-1 font-semibold text-ink-soft transition-colors duration-150 hover:text-ink">
              {t.overview.viewData}
            </summary>
            <div className="mt-2 overflow-x-auto">
              <table className="w-full text-left tabular-nums">
                <thead className="text-ink-soft">
                  <tr className="border-b border-rule">
                    {table.head.map((cell, i) => (
                      <th
                        key={cell}
                        scope="col"
                        className={`py-1.5 pr-4 font-medium ${i >= labels ? 'text-right' : ''}`}
                      >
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
        </>
      )}
    </figure>
  )
}
