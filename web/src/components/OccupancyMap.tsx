import { useMemo } from 'react'
import { t } from '../i18n'
import type { OccupancyMapData, OccupancySeatState } from '../lib/occupancy'
import { AISLE, GAP, LABEL, SIZE, TOP, seatPath } from './seatShape'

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
  const grid = useMemo(() => {
    const rows = new Map<string, OccupancyMapData['seats']>()
    for (const seat of map.seats) {
      const row = rows.get(seat.row)
      if (row) row.push(seat)
      else rows.set(seat.row, [seat])
    }
    return [...rows.entries()]
      .sort(([a], [b]) => a.length - b.length || a.localeCompare(b))
      .map(([row, seats]) => ({ row, seats: [...seats].sort((a, b) => a.number - b.number) }))
  }, [map.seats])

  const seatsPerRow = Math.max(0, ...grid.map((row) => row.seats.length))
  const width = LABEL * 2 + seatsPerRow * (SIZE + GAP) - GAP + AISLE
  const height = TOP + grid.length * (SIZE + GAP)
  const counts = { free: 0, sold: 0, inside: 0 }
  for (const seat of map.seats) counts[seat.state]++

  return (
    <div>
      <svg
        viewBox={`0 0 ${width} ${height}`}
        className="w-full"
        role="img"
        aria-label={`${t.occupancy.mapLabel}: ${t.occupancy.mapSummary(counts.inside, counts.sold, counts.free)}`}
      >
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
        {grid.map(({ row, seats }, r) => {
          const y = TOP + r * (SIZE + GAP)
          return (
            <g key={row}>
              {[LABEL / 2, width - LABEL / 2].map((x) => (
                <text
                  key={x}
                  x={x}
                  y={y + SIZE - 4}
                  textAnchor="middle"
                  fontSize="10"
                  fontWeight="700"
                  fill="var(--ink-soft)"
                >
                  {row}
                </text>
              ))}
              {seats.map((seat, s) => {
                const x = LABEL + s * (SIZE + GAP) + (s >= seatsPerRow / 2 ? AISLE : 0)
                return (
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
                )
              })}
            </g>
          )
        })}
      </svg>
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
