const seat = (x: number, y: number) => `M${x} ${y}v-4a3.5 3.5 0 0 1 7 0v4z`

const INK_SEATS = [
  [3, 19],
  [12, 19],
  [30, 19],
  [3, 29],
  [12, 29],
  [21, 29],
  [30, 29],
]

/**
 * Seatline mark: the screen and two rows of seats in front of it, with your seat in ticket yellow.
 * Ink parts use currentColor, so the mark follows the text colour in both themes.
 */
export function Logo({ className }: { className?: string }) {
  return (
    <svg viewBox="0 0 40 31" className={className} aria-hidden="true">
      <path d="M4 7Q20 1 36 7" fill="none" stroke="currentColor" strokeWidth="2.6" strokeLinecap="round" />
      <g fill="currentColor">
        {INK_SEATS.map(([x, y]) => (
          <path key={`${x}-${y}`} d={seat(x, y)} />
        ))}
      </g>
      <path d={seat(21, 19)} fill="#f3c53a" />
    </svg>
  )
}
