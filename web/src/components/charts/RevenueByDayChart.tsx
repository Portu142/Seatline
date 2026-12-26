import { locale, t } from '../../i18n'
import { formatDay } from '../../lib/dates'
import { formatEuroWhole, formatPercent, occupancy, type OverviewDay } from '../../lib/overview'
import { formatEuro } from '../../lib/sales'
import { ChartFrame } from './ChartFrame'
import { useSeriesFocus } from './useSeriesFocus'

const HEIGHT = 220
const TOP = 12
const BOTTOM = 26
const LEFT = 60
const RIGHT = 16
/** Narrowest a day column gets before the chart scrolls sideways: 8 keeps 30 days (316 px) inside a 320 px phone. */
const MIN_SLOT = 8
const MAX_LABELS = 10
/** Room one axis label needs, in pixels. */
const LABEL_WIDTH = 50
const STROKE = 1.5

/** Round gridline steps (1, 2, 2.5 or 5 × a power of ten) up to and including the top of the scale. */
function ticks(max: number): number[] {
  if (max <= 0) return [0]
  const rough = max / 5
  // Whole euros only: the labels have no cents, and a 2.5 step would show as 3 below 10 €.
  const power = Math.max(10 ** Math.floor(Math.log10(rough)), 1)
  const factors = power >= 10 ? [1, 2, 2.5, 5, 10] : [1, 2, 5, 10]
  const step = factors.map((m) => m * power).find((s) => s >= rough)!
  return Array.from({ length: Math.ceil(max / step) + 1 }, (_, i) => i * step)
}

function axisLabel(date: string, short: boolean): string {
  const [year, month, day] = date.split('-').map(Number)
  const options: Intl.DateTimeFormatOptions = short
    ? { weekday: 'short', day: 'numeric' }
    : { day: 'numeric', month: 'short' }
  return new Date(year, month - 1, day).toLocaleDateString(locale, options)
}

/** One stacked bar per cinema day: online at the bottom (solid ink), counter on top (outlined). */
export function RevenueByDayChart({ days }: { days: OverviewDay[] }) {
  const { active, focused, hovered, markProps } = useSeriesFocus(days.length)
  const totals = days.map((d) => d.webRevenue + d.counterRevenue)
  const best = totals.reduce((b, total, i) => (total > totals[b] ? i : b), 0)
  const summary =
    days.length > 0 && totals[best] > 0
      ? t.overview.revenue.summary(formatDay(days[best].date), formatEuro(totals[best]))
      : t.overview.revenue.none

  const grid = ticks(Math.max(0, ...totals))
  const top = grid[grid.length - 1] || 1

  const lines = (d: OverviewDay, total: number) => [
    formatDay(d.date),
    `${t.overview.web} ${formatEuro(d.webRevenue)}`,
    `${t.overview.counter} ${formatEuro(d.counterRevenue)}`,
    `${t.overview.revenue.total} ${formatEuro(total)}`,
    `${t.overview.tickets} ${d.tickets} · ${formatPercent(occupancy(d.tickets, d.capacity))}`,
  ]

  const legend = (
    <>
      <span className="inline-flex items-center gap-1.5">
        <span className="inline-block size-3 rounded-[1px] bg-ink" aria-hidden="true" />
        {t.overview.web}
      </span>
      <span className="inline-flex items-center gap-1.5">
        <span className="inline-block size-3 rounded-[1px] border-[1.5px] border-ink bg-paper" aria-hidden="true" />
        {t.overview.counter}
      </span>
    </>
  )

  const table = {
    head: [
      t.overview.revenue.day,
      t.overview.web,
      t.overview.counter,
      t.overview.revenue.total,
      t.overview.tickets,
      t.overview.occupancy,
    ],
    rows: days.map((d, i) => [
      formatDay(d.date),
      formatEuro(d.webRevenue),
      formatEuro(d.counterRevenue),
      formatEuro(totals[i]),
      String(d.tickets),
      formatPercent(occupancy(d.tickets, d.capacity)),
    ]),
  }

  const layout = (width: number) => {
    const plotWidth = width - LEFT - RIGHT
    const plotHeight = HEIGHT - TOP - BOTTOM
    const slot = plotWidth / Math.max(days.length, 1)
    return { plotHeight, base: TOP + plotHeight, slot, scale: (amount: number) => (amount / top) * plotHeight }
  }

  const tooltip = (width: number) => {
    if (active === null) return null
    const { base, slot, scale } = layout(width)
    const d = days[active]
    return { x: LEFT + (active + 0.5) * slot, y: base - scale(totals[active]), lines: lines(d, totals[active]) }
  }

  return (
    <ChartFrame
      title={t.overview.revenue.title}
      summary={summary}
      legend={legend}
      table={table}
      minWidth={LEFT + RIGHT + days.length * MIN_SLOT}
      tooltip={tooltip}
    >
      {(width) => {
        const { plotHeight, base, slot, scale } = layout(width)
        const barWidth = Math.min(slot * 0.68, 36)
        const step = Math.max(Math.ceil(days.length / MAX_LABELS), Math.ceil(LABEL_WIDTH / slot))
        const short = days.length <= 7

        return (
          <svg
            viewBox={`0 0 ${width} ${HEIGHT}`}
            width={width}
            height={HEIGHT}
            className="block max-w-none overflow-visible"
            role="img"
            aria-label={summary}
          >
            <g
              data-axis="y"
              fontSize="11"
              fill="var(--ink-soft)"
              textAnchor="end"
              style={{ fontVariantNumeric: 'tabular-nums' }}
            >
              {grid.map((value) => {
                const y = base - scale(value)
                return (
                  <g key={value}>
                    {value > 0 && <line x1={LEFT} x2={width - RIGHT} y1={y} y2={y} stroke="var(--rule)" />}
                    <text x={LEFT - 8} y={y + 4}>
                      {formatEuroWhole(value)}
                    </text>
                  </g>
                )
              })}
            </g>

            {days.map((d, i) => {
              const x = LEFT + i * slot + (slot - barWidth) / 2
              const webHeight = scale(d.webRevenue)
              const counterHeight = scale(d.counterRevenue)
              // A hairline of paper between the two parts, like a perforation.
              const gap = webHeight > 0 && counterHeight > 0 ? 1.5 : 0
              const counterTop = base - webHeight - counterHeight
              const outline = counterHeight - gap > STROKE
              return (
                <g key={d.date}>
                  {hovered === i && (
                    <rect
                      x={LEFT + i * slot}
                      y={TOP}
                      width={slot}
                      height={plotHeight}
                      fill="var(--rule)"
                      opacity="0.6"
                    />
                  )}
                  <rect
                    data-series="web"
                    x={x}
                    y={base - webHeight}
                    width={barWidth}
                    height={webHeight}
                    fill="var(--ink)"
                  />
                  <rect
                    data-series="counter"
                    x={x + STROKE / 2}
                    y={counterTop + STROKE / 2}
                    width={Math.max(barWidth - STROKE, 0)}
                    height={outline ? counterHeight - gap - STROKE : 0}
                    fill="var(--paper)"
                    stroke="var(--ink)"
                    strokeWidth={outline ? STROKE : 0}
                  />
                  {!outline && counterHeight > 0 && (
                    <rect x={x} y={counterTop} width={barWidth} height={STROKE} fill="var(--ink)" />
                  )}
                </g>
              )
            })}

            <line x1={LEFT} x2={width - RIGHT} y1={base} y2={base} stroke="var(--ink)" />

            <g data-axis="x" fontSize="11" fill="var(--ink-soft)" textAnchor="middle">
              {days.map((d, i) =>
                (days.length - 1 - i) % step === 0 ? (
                  <text key={d.date} x={LEFT + (i + 0.5) * slot} y={base + 17}>
                    {axisLabel(d.date, short)}
                  </text>
                ) : null,
              )}
            </g>

            {focused !== null && (
              <rect
                x={LEFT + focused * slot + 1}
                y={TOP - 4}
                width={Math.max(slot - 2, 2)}
                height={plotHeight + 4}
                rx="2"
                fill="none"
                stroke="var(--ink)"
                strokeWidth="1.5"
              />
            )}

            {days.map((d, i) => (
              <rect
                key={d.date}
                {...markProps(i)}
                role="img"
                aria-label={lines(d, totals[i]).join(', ')}
                x={LEFT + i * slot}
                y={TOP}
                width={slot}
                height={plotHeight}
                fill="transparent"
                className="cursor-default outline-none"
              />
            ))}
          </svg>
        )
      }}
    </ChartFrame>
  )
}
