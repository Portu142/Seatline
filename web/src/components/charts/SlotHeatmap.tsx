import { t } from '../../i18n'
import { formatPercent, occupancy, weekdayName, type OverviewSlot } from '../../lib/overview'
import { ChartFrame } from './ChartFrame'
import { useSeriesFocus } from './useSeriesFocus'

const WEEKDAYS = [1, 2, 3, 4, 5, 6, 7]
const BANDS = [0, 1, 2, 3]
const LABEL_WIDTH = 48
const HEADER = 38
const CELL_HEIGHT = 32
const GAP = 3
/** Wider cells only stretch the grid without saying more. */
const MAX_CELL_WIDTH = 132
/** A rough glyph width at 11 px, to decide when a band label needs two lines. */
const CHAR_WIDTH = 6.2

/**
 * Ink coverage for an occupancy. The scale skips the middle on purpose: below half full the cell stays light enough
 * for ink text, from half full it is dark enough for paper text, so the % is readable at ≥4.5:1 in both themes.
 */
function shade(ratio: number): number {
  return ratio < 0.5 ? 0.06 + 0.56 * ratio : 0.68 + 0.54 * (ratio - 0.5)
}

/** "Before 17:00" on one line when it fits, else split at its first space. */
function bandLines(label: string, room: number): string[] {
  const space = label.indexOf(' ')
  if (label.length * CHAR_WIDTH <= room || space < 0) return [label]
  return [label.slice(0, space), label.slice(space + 1)]
}

interface Cell {
  weekday: number
  band: number
  slot: OverviewSlot | undefined
  ratio: number
}

/** A weekday × time band grid; the shade and the text are the occupancy, "—" where nothing was screened. */
export function SlotHeatmap({ slots }: { slots: OverviewSlot[] }) {
  const cells: Cell[] = WEEKDAYS.flatMap((weekday) =>
    BANDS.map((band) => {
      const slot = slots.find((s) => s.weekday === weekday && s.band === band)
      return { weekday, band, slot, ratio: slot ? occupancy(slot.tickets, slot.capacity) : 0 }
    }),
  )
  const { active, focused, hovered, markProps } = useSeriesFocus(cells.length, BANDS.length)

  const present = cells.filter((c) => c.slot)
  const fullest = present.reduce<Cell | undefined>((b, c) => (!b || c.ratio > b.ratio ? c : b), undefined)
  const summary = fullest
    ? t.overview.slots.summary(weekdayName(fullest.weekday, 'long'), fullest.band, formatPercent(fullest.ratio))
    : t.overview.slots.none

  const name = (c: Cell) => `${weekdayName(c.weekday, 'long')} · ${t.overview.slots.bands[c.band]}`
  const lines = (c: Cell) =>
    c.slot
      ? [
          name(c),
          `${t.overview.occupancy} ${formatPercent(c.ratio)}`,
          `${t.overview.tickets} ${t.overview.soldOf(c.slot.tickets, c.slot.capacity)}`,
          `${t.overview.slots.screenings} ${c.slot.screenings}`,
        ]
      : [name(c), t.overview.slots.noScreenings]

  const table = {
    head: [
      t.overview.slots.weekday,
      t.overview.slots.time,
      t.overview.occupancy,
      t.overview.soldSeats,
      t.overview.slots.screenings,
    ],
    labelColumns: 2,
    rows: cells.map((c) => [
      weekdayName(c.weekday, 'long'),
      t.overview.slots.bands[c.band],
      c.slot ? formatPercent(c.ratio) : '—',
      c.slot ? t.overview.soldOf(c.slot.tickets, c.slot.capacity) : '—',
      c.slot ? String(c.slot.screenings) : '—',
    ]),
  }

  const layout = (width: number) => {
    const cellWidth = Math.min((width - LABEL_WIDTH) / BANDS.length, MAX_CELL_WIDTH)
    const at = (i: number) => ({
      x: LABEL_WIDTH + (i % BANDS.length) * cellWidth,
      y: HEADER + Math.floor(i / BANDS.length) * CELL_HEIGHT,
    })
    return { cellWidth, at }
  }

  const tooltip = (width: number) => {
    if (active === null) return null
    const { cellWidth, at } = layout(width)
    const { x, y } = at(active)
    return { x: x + cellWidth / 2, y: y + GAP / 2, lines: lines(cells[active]) }
  }

  const legend = (
    <>
      <span className="inline-flex items-center gap-1.5">
        {t.overview.slots.emptier}
        <svg width="70" height="12" viewBox="0 0 70 12" aria-hidden="true">
          {[0, 0.25, 0.45, 0.55, 0.75, 1].map((ratio, i) => (
            <rect
              key={ratio}
              x={i * 12}
              y="0"
              width="10"
              height="12"
              rx="1"
              fill="var(--ink)"
              fillOpacity={shade(ratio)}
            />
          ))}
        </svg>
        {t.overview.slots.fuller}
      </span>
      <span className="inline-flex items-center gap-1.5">
        <span
          className="inline-flex h-3.5 w-6 items-center justify-center rounded-[1px] border border-dashed border-ink-soft/50 text-[10px]"
          aria-hidden="true"
        >
          —
        </span>
        {t.overview.slots.noScreenings}
      </span>
    </>
  )

  return (
    <ChartFrame title={t.overview.slots.title} summary={summary} legend={legend} table={table} tooltip={tooltip}>
      {(width) => {
        const { cellWidth, at } = layout(width)
        const height = HEADER + WEEKDAYS.length * CELL_HEIGHT
        return (
          <svg
            viewBox={`0 0 ${width} ${height}`}
            width={width}
            height={height}
            className="block max-w-none overflow-visible"
            role="img"
            aria-label={summary}
          >
            <g fontSize="11" fill="var(--ink-soft)" textAnchor="middle">
              {BANDS.map((band) => {
                const label = bandLines(t.overview.slots.bands[band], cellWidth - 6)
                const x = LABEL_WIDTH + (band + 0.5) * cellWidth
                return (
                  <text key={band} x={x} y={HEADER - 8 - (label.length - 1) * 13}>
                    {label.map((line, i) => (
                      <tspan key={i} x={x} dy={i === 0 ? 0 : 13}>
                        {line}
                      </tspan>
                    ))}
                  </text>
                )
              })}
            </g>
            <g fontSize="11" fill="var(--ink-soft)">
              {WEEKDAYS.map((weekday, row) => (
                <text key={weekday} x={0} y={HEADER + row * CELL_HEIGHT + CELL_HEIGHT / 2 + 4}>
                  {weekdayName(weekday, 'short')}
                </text>
              ))}
            </g>

            {cells.map((c, i) => {
              const { x, y } = at(i)
              const w = cellWidth - GAP
              const h = CELL_HEIGHT - GAP
              return (
                <g key={i} data-cell>
                  {c.slot ? (
                    <rect
                      x={x}
                      y={y}
                      width={w}
                      height={h}
                      rx="2"
                      fill="var(--ink)"
                      fillOpacity={shade(c.ratio)}
                      stroke={hovered === i ? 'var(--ink)' : 'var(--rule)'}
                    />
                  ) : (
                    <rect
                      x={x + 0.5}
                      y={y + 0.5}
                      width={w - 1}
                      height={h - 1}
                      rx="2"
                      fill="none"
                      stroke={hovered === i ? 'var(--ink)' : 'var(--ink-soft)'}
                      strokeOpacity={hovered === i ? 1 : 0.5}
                      strokeDasharray="3 3"
                    />
                  )}
                  <text
                    x={x + w / 2}
                    y={y + h / 2 + 4}
                    fontSize="12"
                    fontWeight={c.slot ? 700 : 400}
                    textAnchor="middle"
                    fill={c.slot ? (c.ratio >= 0.5 ? 'var(--paper)' : 'var(--ink)') : 'var(--ink-soft)'}
                    style={{ fontVariantNumeric: 'tabular-nums' }}
                  >
                    {c.slot ? formatPercent(c.ratio) : '—'}
                  </text>
                </g>
              )
            })}

            {focused !== null && (
              <rect
                x={at(focused).x - 2.5}
                y={at(focused).y - 2.5}
                width={cellWidth - GAP + 5}
                height={CELL_HEIGHT - GAP + 5}
                rx="3"
                fill="none"
                stroke="var(--ink)"
                strokeWidth="1.5"
              />
            )}

            {cells.map((c, i) => {
              const { x, y } = at(i)
              return (
                <rect
                  key={i}
                  {...markProps(i)}
                  aria-label={lines(c).join(', ')}
                  x={x}
                  y={y}
                  width={cellWidth - GAP}
                  height={CELL_HEIGHT - GAP}
                  fill="transparent"
                  className="cursor-default outline-none"
                />
              )
            })}
          </svg>
        )
      }}
    </ChartFrame>
  )
}
