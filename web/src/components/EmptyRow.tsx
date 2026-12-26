/** Half of a seat's width and the gap to the next one. */
const PITCH = 34
const SEATS = 8
const seat = (x: number, y: number) => `M${x} ${y}v-14a10 10 0 0 1 20 0v14z`

/** A hall with a row that is not there: the seats of the middle one are only an outline. `yours` marks one of them. */
export function EmptyRow({ yours, className }: { yours: number; className?: string }) {
  return (
    <svg viewBox="0 0 290 176" className={className} aria-hidden="true">
      <path d="M20 26Q145 4 270 26" fill="none" stroke="currentColor" strokeWidth="5" strokeLinecap="round" />
      {[74, 118, 162].map((y, row) =>
        Array.from({ length: SEATS }, (_, i) => {
          const missing = row === 1
          const mark = missing && i === yours
          return (
            <path
              key={`${row}-${i}`}
              d={seat(17 + i * PITCH, y)}
              fill={mark ? 'var(--ticket)' : missing ? 'none' : 'currentColor'}
              stroke={mark ? 'var(--on-ticket)' : missing ? 'var(--ink-soft)' : 'none'}
              strokeWidth="1.5"
              strokeDasharray={missing && !mark ? '4 4' : undefined}
            />
          )
        }),
      )}
    </svg>
  )
}
