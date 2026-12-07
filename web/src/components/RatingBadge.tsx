import { ratingLabel, ratingLongLabel } from '../lib/ratings'

/** Age rating as a small outlined badge: the short label for sight, the long one for assistive tech. */
export function RatingBadge({ rating }: { rating: string }) {
  return (
    <span
      className="rounded-sm border border-ink-soft px-1.5 py-px text-xs font-semibold"
      title={ratingLongLabel(rating)}
    >
      <span aria-hidden="true">{ratingLabel(rating)}</span>
      <span className="sr-only">{ratingLongLabel(rating)}</span>
    </span>
  )
}
