import { t } from '../i18n'

/** Short badge text for an age rating: "All ages", "12+". Unknown ratings are shown as they are. */
export function ratingLabel(rating: string): string {
  if (rating === 'TP') return t.ratings.allAges
  return isAge(rating) ? t.ratings.short(rating) : rating
}

/** Accessible name for an age rating. Unknown ratings are returned as they are. */
export function ratingLongLabel(rating: string): string {
  if (rating === 'TP') return t.ratings.allAgesLong
  return isAge(rating) ? t.ratings.long(rating) : rating
}

const isAge = (rating: string) => /^\d+$/.test(rating)
