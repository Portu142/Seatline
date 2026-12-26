import { t } from '../../i18n'
import { formatPercent, occupancy, type OverviewMovie } from '../../lib/overview'
import { formatEuro } from '../../lib/sales'
import { ChartFrame } from './ChartFrame'
import { useSeriesFocus } from './useSeriesFocus'

const ROW = 46
const BAR_Y = 24
const BAR_HEIGHT = 10
const PAD = 4
/** Room kept for "62 % · 124 / 200" at the right of the title line. */
const FIGURES_WIDTH = 130
/** A rough average glyph width at 13 px, to cut long titles before they run into the figures. */
const CHAR_WIDTH = 7.4

function fit(title: string, room: number): string {
  const max = Math.max(Math.floor(room / CHAR_WIDTH), 4)
  return title.length > max ? `${title.slice(0, max - 1).trimEnd()}…` : title
}

/** One horizontal bar per film, in the order given (the API sends them fullest first). */
export function FilmOccupancyChart({ movies }: { movies: OverviewMovie[] }) {
  const { active, focused, hovered, markProps } = useSeriesFocus(movies.length)
  const ratios = movies.map((m) => occupancy(m.tickets, m.capacity))
  const fullest = ratios.reduce((b, ratio, i) => (ratio > ratios[b] ? i : b), 0)
  const summary =
    movies.length > 0
      ? t.overview.films.summary(movies[fullest].title, formatPercent(ratios[fullest]))
      : t.overview.films.none
  const height = Math.max(movies.length * ROW, ROW / 2) + PAD

  const lines = (m: OverviewMovie, ratio: number) => [
    m.title,
    `${t.overview.occupancy} ${formatPercent(ratio)}`,
    `${t.overview.tickets} ${t.overview.soldOf(m.tickets, m.capacity)}`,
    `${t.overview.films.revenue} ${formatEuro(m.revenue)}`,
  ]

  const table = {
    head: [t.overview.films.film, t.overview.occupancy, t.overview.soldSeats, t.overview.films.revenue],
    rows: movies.map((m, i) => [
      m.title,
      formatPercent(ratios[i]),
      t.overview.soldOf(m.tickets, m.capacity),
      formatEuro(m.revenue),
    ]),
  }

  const tooltip = (width: number) => {
    if (active === null) return null
    const x = PAD + (width - 2 * PAD) * Math.max(ratios[active], 0.02)
    return { x, y: PAD + active * ROW + BAR_Y, lines: lines(movies[active], ratios[active]) }
  }

  return (
    <ChartFrame title={t.overview.films.title} summary={summary} table={table} tooltip={tooltip}>
      {(width) => {
        const barWidth = width - 2 * PAD
        return (
          <svg
            viewBox={`0 0 ${width} ${height}`}
            width={width}
            height={height}
            className="block max-w-none overflow-visible"
            role="img"
            aria-label={summary}
          >
            {movies.length === 0 && (
              <text x={PAD} y={PAD + 16} fontSize="13" fill="var(--ink-soft)">
                {t.overview.films.none}
              </text>
            )}
            {movies.map((m, i) => {
              const y = PAD + i * ROW
              return (
                <g key={m.movieId} data-film>
                  {hovered === i && (
                    <rect x={0} y={y} width={width} height={ROW - 4} rx="2" fill="var(--rule)" opacity="0.6" />
                  )}
                  <text x={PAD} y={y + 16} fontSize="13" fontWeight="600" fill="var(--ink)">
                    {fit(m.title, barWidth - FIGURES_WIDTH)}
                  </text>
                  <text
                    x={width - PAD}
                    y={y + 16}
                    fontSize="12"
                    textAnchor="end"
                    fill="var(--ink-soft)"
                    style={{ fontVariantNumeric: 'tabular-nums' }}
                  >
                    <tspan fontWeight="700" fill="var(--ink)">
                      {formatPercent(ratios[i])}
                    </tspan>
                    {` · ${t.overview.soldOf(m.tickets, m.capacity)}`}
                  </text>
                  <rect x={PAD} y={y + BAR_Y} width={barWidth} height={BAR_HEIGHT} rx="1" fill="var(--rule)" />
                  <rect
                    x={PAD}
                    y={y + BAR_Y}
                    width={barWidth * ratios[i]}
                    height={BAR_HEIGHT}
                    rx="1"
                    fill="var(--ink)"
                  />
                </g>
              )
            })}
            {focused !== null && (
              <rect
                x={1}
                y={PAD + focused * ROW - 3}
                width={width - 2}
                height={ROW - 2}
                rx="2"
                fill="none"
                stroke="var(--ink)"
                strokeWidth="1.5"
              />
            )}
            {movies.map((m, i) => (
              <rect
                key={m.movieId}
                {...markProps(i)}
                role="img"
                aria-label={lines(m, ratios[i]).join(', ')}
                x={0}
                y={PAD + i * ROW - 2}
                width={width}
                height={ROW - 2}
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
