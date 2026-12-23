import { shade } from './shade'

/** The legend of the ink scale: six steps between the words for its two ends. */
export function ShadeScale({ from, to }: { from: string; to: string }) {
  return (
    <span className="inline-flex items-center gap-1.5">
      {from}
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
      {to}
    </span>
  )
}
