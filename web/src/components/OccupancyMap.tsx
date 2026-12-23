import { useMemo } from 'react'
import { t } from '../i18n'
import { planLayout } from '../lib/hallPlan'
import type { OccupancyMapData, OccupancySeatState } from '../lib/occupancy'
import { HallDrawing, RowLetters } from './HallDrawing'
import { seatPath } from './seatShape'

const FILL: Record<OccupancySeatState, string> = {
  free: 'transparent',
  sold: 'var(--sold)',
  inside: 'var(--verdict-ok)',
}

const STROKE: Record<OccupancySeatState, string> = {
  free: 'var(--ink-soft)',
  sold: 'var(--sold)',
  inside: 'var(--verdict-ok)',
}

/** The hall as staff see it: every seat is free, sold or inside. Read-only, drawn with the customer map's seat shape. */
export function OccupancyMap({ map }: { map: OccupancyMapData }) {
  const layout = useMemo(() => planLayout(map.seats, map.lines, map.columns), [map])
  const counts = { free: 0, sold: 0, inside: 0 }
  for (const seat of map.seats) counts[seat.state]++

  return (
    <div>
      <HallDrawing
        layout={layout}
        scrollLabel={t.occupancy.scrollLabel}
        role="img"
        aria-label={`${t.occupancy.mapLabel}: ${t.occupancy.mapSummary(counts.inside, counts.sold, counts.free)}`}
      >
        {layout.rows.map((row) => (
          <g key={row.line}>
            <RowLetters row={row} width={layout.width} />
            {row.seats.map(({ seat, x, y }) => (
              <g key={seat.id}>
                <title>{t.screening.seatLabel(seat.row, seat.number, t.occupancy.seatStates[seat.state])}</title>
                <path
                  d={seatPath(x, y)}
                  fill={FILL[seat.state]}
                  stroke={STROKE[seat.state]}
                  strokeWidth="1.3"
                  className="transition-[fill,stroke] duration-300"
                />
                {seat.state === 'inside' && (
                  <path
                    d={`M${x + 4.5} ${y + 8}l2.5 2.5l4.5 -5`}
                    fill="none"
                    stroke="var(--on-verdict)"
                    strokeWidth="1.6"
                    strokeLinecap="round"
                    strokeLinejoin="round"
                  />
                )}
              </g>
            ))}
          </g>
        ))}
      </HallDrawing>
      <OccupancyLegend />
    </div>
  )
}

export function OccupancyLegend() {
  const items = [
    { label: t.occupancy.inside, swatch: 'border-verdict-ok bg-verdict-ok' },
    { label: t.occupancy.soldNotInside, swatch: 'border-sold bg-sold' },
    { label: t.occupancy.free, swatch: 'border-ink-soft' },
  ]
  return (
    <ul
      className="mt-4 flex flex-wrap justify-center gap-x-6 gap-y-2 text-sm text-ink-soft"
      aria-label={t.screening.key}
    >
      {items.map((item) => (
        <li key={item.label} className="flex items-center gap-2">
          <span
            aria-hidden="true"
            className={`block h-[15px] w-4 rounded-t-[7px] rounded-b-[3px] border-[1.5px] ${item.swatch}`}
          />
          {item.label}
        </li>
      ))}
    </ul>
  )
}
