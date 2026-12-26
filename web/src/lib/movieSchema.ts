import { z } from './zod'
import { t } from '../i18n'
import { AGE_RATINGS } from './catalog'

const isHttpsUrl = (value: string) => {
  try {
    return new URL(value).protocol === 'https:'
  } catch {
    return false
  }
}

/** A poster bundled with the web app (`web/public/posters`), as the API accepts it. */
const bundledPoster = /^\/posters\/[a-z0-9-]+\.svg$/

/** Mirrors the API's movie rules. `posterUrl` is an empty string when left blank in a form. */
const movieErrors = t.movieForm.errors

export const movieSchema = z.object({
  title: z.string().trim().min(1, movieErrors.titleMissing).max(200, movieErrors.titleTooLong),
  synopsis: z.string().trim().min(1, movieErrors.synopsisMissing).max(2000, movieErrors.synopsisTooLong),
  titleEs: z.string().trim().min(1, movieErrors.titleEsMissing).max(200, movieErrors.titleTooLong),
  synopsisEs: z.string().trim().min(1, movieErrors.synopsisEsMissing).max(2000, movieErrors.synopsisTooLong),
  durationMinutes: z
    .number(movieErrors.durationMissing)
    .int(movieErrors.durationWhole)
    .min(1, movieErrors.durationTooShort)
    .max(400, movieErrors.durationTooLong),
  ageRating: z.enum(AGE_RATINGS, movieErrors.ratingMissing),
  posterUrl: z
    .string()
    .trim()
    .max(500, movieErrors.posterTooLong)
    .refine((value) => value === '' || bundledPoster.test(value) || isHttpsUrl(value), movieErrors.posterUrl),
})

/** In a public demo the API only takes the bundled posters. */
export const demoMovieSchema = movieSchema.extend({
  posterUrl: z
    .string()
    .trim()
    .max(500, movieErrors.posterTooLong)
    .refine((value) => value === '' || bundledPoster.test(value), movieErrors.posterOwn),
})

export type MovieFormValues = z.infer<typeof movieSchema>
