import { keepPreviousData, useQuery } from '@tanstack/react-query'
import { useId, useMemo, useState } from 'react'
import { t } from '../../i18n'
import { hallName } from '../../lib/hallNames'
import { GAP, SEAT_KEYS, SIZE, nextSeat, planLayout } from '../../lib/hallPlan'
import {
  formatPercent,
  occupancy,
  overviewApi,
  overviewKeys,
  type HallSeatSales,
  type SeatSales,
  type SeatSalesHall,
  type SeatSalesSeat,
} from '../../lib/overview'
import { seatSalesSummary } from '../../lib/seatSales'
import { HallScreen, RowLetters } from '../HallDrawing'
import { LoadError } from '../LoadError'
import { seatPath } from '../seatShape'
import { ChartFrame } from './ChartFrame'
import { shade } from './shade'
import { ShadeScale } from './ShadeScale'
import { TOOLTIP_GAP, tooltipHeight } from './tooltip'
import { useSeriesFocus } from './useSeriesFocus'

/** Pixels per unit of the plan: from 24 to 36 px from one seat to the next. */
const MIN_SCALE = 24 / (SIZE + GAP)
const MAX_SCALE = 36 / (SIZE + GAP)
/** Seat, screenings, percentage and "Wheelchair space". */
const MOST_LINES = 4

const NO_SEATS: SeatSalesSeat[] = []
const SWATCH = 'h-[15px] w-4 rounded-t-[7px] rounded-b-[3px] border-[1.5px] border-ink-soft'

function summaryOf(hall: HallSeatSales): string {
  const summary = seatSalesSummary(hall)
  // Of one screening, a row's average is the share of its seats that sold.
  const single = hall.screenings === 1
  switch (summary.kind) {
    case 'none':
      return t.overview.seats.none
    case 'few':
      return t.overview.seats.few
    case 'even':
      return (single ? t.overview.seats.evenOnce : t.overview.seats.even)(formatPercent(summary.ratio))
    case 'rows':
      return (single ? t.overview.seats.summaryOnce : t.overview.seats.summary)(
        summary.best.row,
        formatPercent(summary.best.ratio),
        summary.least.row,
        formatPercent(summary.least.ratio),
      )
  }
}

interface HallChoiceProps {
  halls: SeatSalesHall[]
  /** The hall shown as chosen. */
  value: string | undefined
  onChoose: (hallId: string) => void
  /** Leaves out the number of screenings, while it is not that of the map on screen. */
  bare: boolean
}

/** The hall of the map, as a select when there are several, and its screenings in the period. */
function HallChoice({ halls, value, onChoose, bare }: HallChoiceProps) {
  const id = useId()
  const hall = halls.find((h) => h.id === value)
  return (
    <div className="flex flex-wrap items-center gap-x-3 gap-y-2 text-sm">
      {halls.length > 1 ? (
        <>
          <label htmlFor={id} className="font-medium">
            {t.halls.label}
          </label>
          <select
            id={id}
            value={value}
            onChange={(event) => onChoose(event.target.value)}
            className="h-11 max-w-full rounded-md border border-rule bg-paper px-3 py-2 text-base sm:h-auto sm:text-sm"
          >
            {halls.map((h) => (
              <option key={h.id} value={h.id}>
                {hallName(h.name)}
              </option>
            ))}
          </select>
        </>
      ) : (
        hall && <span className="font-medium">{hallName(hall.name)}</span>
      )}
      {hall && !bare && (
        <span className="text-ink-soft tabular-nums">{t.overview.seats.screenings(hall.screenings)}</span>
      )}
    </div>
  )
}

function Placeholder() {
  const block = 'rounded-sm bg-paper-2'
  return (
    <div role="status" className="border-t-2 border-rule pt-3">
      <span className="sr-only">{t.overview.seats.loading}</span>
      <div aria-hidden="true" className="motion-safe:animate-pulse">
        <div className={`h-5 w-1/3 ${block}`} />
        <div className={`mt-2 h-4 w-1/2 ${block}`} />
        <div className={`mt-4 h-96 ${block}`} />
      </div>
    </div>
  )
}

interface SeatSalesChartProps {
  from: string
  to: string
  /** The hall the admin chose, kept by the page; undefined for the first one with screenings. */
  hallId: string | undefined
  onChooseHall: (hallId: string) => void
}

/**
 * The plan of one hall, each seat as dark as the share of the period's screenings it was sold in. It loads apart from
 * the rest of the overview, so a failure here leaves the other charts.
 */
export function SeatSalesChart({ from, to, hallId, onChooseHall }: SeatSalesChartProps) {
  const query = useQuery({
    queryKey: overviewKeys.seats(from, to, hallId),
    queryFn: () => overviewApi.seats(from, to, hallId),
    // Another hall or period keeps the last map on screen, dimmed, until its own arrives.
    placeholderData: keepPreviousData,
  })
  const data = query.isError ? undefined : query.data
  const stale = query.isPlaceholderData

  // A failed request has no halls; the last ones keep the choice on screen, so another hall can be tried.
  const [last, setLast] = useState<SeatSales>()
  if (query.data && query.data !== last) setLast(query.data)
  const halls = (data ?? last)?.halls ?? []
  const waiting = (stale || !data) && halls.some((h) => h.id === hallId)
  const shownHall = waiting ? hallId : (data ?? last)?.hall?.id

  const hall = data?.hall
  const layout = useMemo(() => planLayout(hall?.seats ?? NO_SEATS, hall?.lines ?? 0, hall?.columns ?? 0), [hall])
  const summary = useMemo(() => (hall ? summaryOf(hall) : ''), [hall])
  const seats = useMemo(
    () =>
      layout.rows
        .flatMap((row) => row.seats)
        .map((placed) => ({ ...placed, ratio: occupancy(placed.seat.sold, hall?.screenings ?? 0) })),
    [layout, hall],
  )
  const { active, focused, hovered, markProps } = useSeriesFocus(
    seats.length,
    (index, key) => {
      if (!SEAT_KEYS.includes(key)) return null
      const next = nextSeat(layout, seats[index].seat.id, key)
      // At an edge it stays where it is, so the key does not scroll the page instead.
      return next === null ? index : seats.findIndex(({ seat }) => seat.id === next)
    },
    hall?.id,
  )

  if (query.isPending) return <Placeholder />

  const lines = ({ seat, ratio }: (typeof seats)[number]) => [
    t.overview.seats.name(seat.row, seat.number),
    t.overview.seats.soldIn(seat.sold, hall?.screenings ?? 0),
    formatPercent(ratio),
    ...(seat.kind === 'Accessible' ? [t.screening.accessible] : []),
  ]

  const table = {
    head: [t.overview.seats.row, t.overview.seats.seat, t.overview.seats.percent, t.overview.seats.soldScreenings],
    labelColumns: 2,
    rows: seats.map(({ seat, ratio }) => [
      seat.row,
      String(seat.number),
      formatPercent(ratio),
      t.overview.soldOf(seat.sold, hall?.screenings ?? 0),
    ]),
  }

  const drawingAt = (width: number) => {
    const scale = Math.min(Math.max(width / layout.width, MIN_SCALE), MAX_SCALE)
    // The first rows have their detail below, which in a hall of few rows needs more room than the plan.
    const room = layout.rows
      .map((row) => ({ top: row.y * scale, bottom: (row.y + SIZE) * scale }))
      .filter(({ top }) => top < tooltipHeight(MOST_LINES) + TOOLTIP_GAP)
      .map(({ bottom }) => bottom + TOOLTIP_GAP + tooltipHeight(MOST_LINES))
    return {
      scale,
      left: Math.max((width - layout.width * scale) / 2, 0),
      height: Math.ceil(Math.max(layout.height * scale, ...room)),
    }
  }

  const tooltip = (width: number) => {
    if (active === null) return null
    const { scale, left } = drawingAt(width)
    const { x, y } = seats[active]
    return {
      x: left + (x + SIZE / 2) * scale,
      y: y * scale,
      bottom: (y + SIZE) * scale,
      lines: lines(seats[active]),
    }
  }

  const legend = (
    <>
      <span className="inline-flex items-center gap-1.5">
        <span aria-hidden="true" className={`block ${SWATCH}`} />
        {t.overview.seats.never}
      </span>
      <ShadeScale from={t.overview.seats.less} to={t.overview.seats.more} />
      <span className="inline-flex items-center gap-1.5">
        <span aria-hidden="true" className={`flex items-center justify-center ${SWATCH}`}>
          <span className="block size-1 rounded-full bg-ink" />
        </span>
        {t.screening.accessible}
      </span>
    </>
  )

  let instead = null
  if (query.isError) {
    instead = (
      <LoadError
        className="text-alert"
        message={t.overview.seats.loadError}
        error={query.error}
        onRetry={() => void query.refetch()}
      />
    )
  } else if (!hall) {
    instead = <p className="text-ink-soft">{t.overview.slots.none}</p>
  }

  return (
    <div aria-busy={stale} className={`min-w-0 transition-opacity duration-200 ${stale ? 'opacity-50' : ''}`}>
      <ChartFrame
        title={t.overview.seats.title}
        summary={summary}
        controls={
          halls.length > 0 && (
            <HallChoice halls={halls} value={shownHall} onChoose={onChooseHall} bare={!data || stale} />
          )
        }
        legend={legend}
        table={table}
        tooltip={tooltip}
        minWidth={Math.ceil(layout.width * MIN_SCALE)}
        centredFor={hall?.id}
        instead={instead}
        announces={false}
      >
        {(width) => {
          const { scale, left, height } = drawingAt(width)
          return (
            <svg
              viewBox={`0 0 ${width} ${height}`}
              width={width}
              height={height}
              className="block max-w-none overflow-visible transition-none"
              role="group"
              aria-label={summary}
            >
              <g transform={`translate(${left} 0) scale(${scale})`}>
                <HallScreen width={layout.width} />
                {layout.rows.map((row) => (
                  <RowLetters key={row.line} row={row} width={layout.width} />
                ))}
                {focused !== null && (
                  <rect
                    x={seats[focused].x - 2.5}
                    y={seats[focused].y - 3}
                    width={SIZE + 5}
                    height={SIZE + 4.5}
                    rx="4"
                    fill="none"
                    stroke="var(--ink)"
                    strokeWidth="1.5"
                  />
                )}
                {seats.map(({ seat, x, y, ratio }, i) => (
                  <g key={seat.id}>
                    <path
                      d={seatPath(x, y)}
                      {...(seat.sold > 0 ? { fill: 'var(--ink)', fillOpacity: shade(ratio) } : { fill: 'none' })}
                      stroke={hovered === i ? 'var(--ink)' : 'var(--ink-soft)'}
                      strokeWidth="1.3"
                    />
                    {seat.kind === 'Accessible' && (
                      <circle
                        cx={x + SIZE / 2}
                        cy={y + SIZE / 2 - 0.5}
                        r="2"
                        fill={ratio >= 0.5 ? 'var(--paper)' : 'var(--ink)'}
                      />
                    )}
                    <rect
                      {...markProps(i)}
                      role="img"
                      aria-label={lines(seats[i]).join(', ')}
                      x={x - GAP / 2}
                      y={y - GAP / 2}
                      width={SIZE + GAP}
                      height={SIZE + GAP}
                      fill="transparent"
                      className="cursor-default outline-none"
                    />
                  </g>
                ))}
              </g>
            </svg>
          )
        }}
      </ChartFrame>
    </div>
  )
}
