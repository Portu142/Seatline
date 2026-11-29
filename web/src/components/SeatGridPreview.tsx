import { t } from '../i18n'

const ROWS = 'ABCDEFGHIJ'.split('')
const SEATS_PER_ROW = 20

// A few seats shown as sold / being chosen / yours, so the preview reads as a real seat map.
const SOLD = new Set(['C7', 'C8', 'D12', 'D13', 'E3', 'E4', 'E5', 'F14', 'F15', 'G9', 'G10', 'H1', 'H2', 'I18'])
const HELD = new Set(['F7', 'F8', 'F9', 'B15', 'B16'])
const YOURS = new Set(['E10', 'E11'])
const ACCESSIBLE = new Set(['J1', 'J2', 'J19', 'J20'])

const SIZE = 16
const GAP = 4
const AISLE = 14
const LABEL = 18
const TOP = 44

/** Decorative preview of the 200-seat hall (10 rows × 20 seats). The interactive map arrives in block 3. */
export function SeatGridPreview() {
  const width = LABEL * 2 + SEATS_PER_ROW * (SIZE + GAP) - GAP + AISLE
  const height = TOP + ROWS.length * (SIZE + GAP)
  const seatPath = (x: number, y: number) =>
    `M${x} ${y + SIZE - 2}v-${SIZE - 9}a${SIZE / 2} 7 0 0 1 ${SIZE} 0v${SIZE - 9}z`

  return (
    <svg viewBox={`0 0 ${width} ${height}`} className="w-full" role="img" aria-label={t.home.previewLabel}>
      <defs>
        <pattern id="held-hatch" width="4" height="4" patternUnits="userSpaceOnUse" patternTransform="rotate(45)">
          <rect width="1.5" height="4" fill="var(--ink-soft)" />
        </pattern>
      </defs>
      <path
        d={`M${LABEL + 8} 22 Q${width / 2} 2 ${width - LABEL - 8} 22`}
        stroke="currentColor"
        strokeWidth="2.5"
        fill="none"
        strokeLinecap="round"
      />
      <text x={width / 2} y="34" textAnchor="middle" fontSize="9" fill="var(--ink-soft)">
        {t.home.screen}
      </text>
      {ROWS.map((row, r) => {
        const y = TOP + r * (SIZE + GAP)
        return (
          <g
            key={row}
            className="animate-[row-in_500ms_var(--ease-out)_both]"
            style={{ animationDelay: `${r * 45}ms` }}
          >
            <text
              x={LABEL / 2}
              y={y + SIZE - 4}
              textAnchor="middle"
              fontSize="10"
              fontWeight="700"
              fill="var(--ink-soft)"
            >
              {row}
            </text>
            {Array.from({ length: SEATS_PER_ROW }, (_, s) => {
              const id = `${row}${s + 1}`
              const x = LABEL + s * (SIZE + GAP) + (s >= SEATS_PER_ROW / 2 ? AISLE : 0)
              const fill = YOURS.has(id)
                ? 'var(--ticket)'
                : SOLD.has(id)
                  ? 'var(--sold)'
                  : HELD.has(id)
                    ? 'url(#held-hatch)'
                    : 'transparent'
              const stroke = YOURS.has(id) ? 'var(--ticket)' : SOLD.has(id) ? 'var(--sold)' : 'var(--ink-soft)'
              return (
                <g key={id}>
                  <path d={seatPath(x, y)} fill={fill} stroke={stroke} strokeWidth="1.3" />
                  {ACCESSIBLE.has(id) && (
                    <circle cx={x + SIZE / 2} cy={y + SIZE / 2 - 0.5} r="2" fill="var(--ink-soft)" />
                  )}
                </g>
              )
            })}
            <text
              x={width - LABEL / 2}
              y={y + SIZE - 4}
              textAnchor="middle"
              fontSize="10"
              fontWeight="700"
              fill="var(--ink-soft)"
            >
              {row}
            </text>
          </g>
        )
      })}
    </svg>
  )
}
