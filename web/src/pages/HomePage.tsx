import { useQuery } from '@tanstack/react-query'
import { useMemo, useState } from 'react'
import { Link } from 'react-router'
import { BillboardSkeleton } from '../components/BillboardSkeleton'
import { Poster } from '../components/Poster'
import { RatingBadge } from '../components/RatingBadge'
import { t } from '../i18n'
import { LoadError } from '../components/LoadError'
import { catalogApi, movieSynopsis, queryKeys, type Movie } from '../lib/catalog'
import { formatDay, formatTime, localDate, nextDays } from '../lib/dates'
import { hallName } from '../lib/hallNames'
import { purchaseApi, type PublicScreening } from '../lib/purchase'

/** Billboard rows whose poster is likely on screen at first paint, so it is not lazy-loaded. */
const EAGER_POSTERS = 2

interface BillboardEntry {
  movieId: string
  title: string
  movie: Movie | undefined
  screenings: PublicScreening[]
}

/** Screenings of one local day grouped by movie, in order of each movie's first start time. */
function entriesFor(day: string, screenings: PublicScreening[], movies: Movie[]): BillboardEntry[] {
  const byId = new Map(movies.map((movie) => [movie.id, movie]))
  const entries = new Map<string, BillboardEntry>()
  for (const screening of screenings) {
    if (screening.status !== 'Scheduled' || localDate(screening.startsAt) !== day) continue
    let entry = entries.get(screening.movieId)
    if (!entry) {
      entry = {
        movieId: screening.movieId,
        title: screening.movieTitle,
        movie: byId.get(screening.movieId),
        screenings: [],
      }
      entries.set(screening.movieId, entry)
    }
    entry.screenings.push(screening)
  }
  for (const entry of entries.values()) entry.screenings.sort((a, b) => a.startsAt.localeCompare(b.startsAt))
  return [...entries.values()]
}

export function HomePage() {
  const [days] = useState(() => nextDays(7))
  const [day, setDay] = useState(days[0])

  const screenings = useQuery({ queryKey: queryKeys.screenings, queryFn: purchaseApi.screenings })
  const movies = useQuery({ queryKey: queryKeys.movies, queryFn: catalogApi.movies })

  const entries = useMemo(
    () => (screenings.data ? entriesFor(day, screenings.data, movies.data ?? []) : []),
    [day, screenings.data, movies.data],
  )
  const onShow = (d: string) =>
    screenings.data?.some((one) => one.status === 'Scheduled' && localDate(one.startsAt) === d) ?? false
  // The first later day with something on or, on the last ones, the first of the week.
  const nextDay = entries.length > 0 ? undefined : (days.find((d) => d > day && onShow(d)) ?? days.find(onShow))

  return (
    <div className="py-12 sm:py-16">
      <section aria-labelledby="hero-title" className="max-w-3xl">
        <h1 id="hero-title" className="font-display text-[clamp(3.25rem,9vw,7rem)]">
          {t.home.title}
        </h1>
        <p className="mt-6 max-w-xl text-lg text-ink-soft">{t.home.lede}</p>
      </section>

      <section aria-labelledby="billboard-title" className="mt-14 sm:mt-20">
        <h2 id="billboard-title" className="font-display text-4xl">
          {t.billboard.title}
        </h2>

        <div role="group" aria-label={t.billboard.chooseDay} className="mt-4 flex gap-2 overflow-x-auto pb-2">
          {days.map((d) => (
            <button
              key={d}
              type="button"
              aria-pressed={d === day}
              onClick={() => setDay(d)}
              className={`rounded px-3.5 py-2 text-sm font-medium whitespace-nowrap transition-colors duration-200 ${
                d === day ? 'bg-ink text-paper' : 'text-ink-soft hover:text-ink'
              }`}
            >
              {formatDay(d)}
            </button>
          ))}
        </div>

        {/* The rows need the film details too, so the skeleton holds until both have arrived (or failed). */}
        {screenings.isPending || (screenings.data && movies.isPending) ? <BillboardSkeleton /> : null}
        {screenings.isError && (
          <LoadError
            className="mt-6 alert"
            message={t.billboard.loadError}
            error={screenings.error}
            onRetry={() => void screenings.refetch()}
          />
        )}
        {screenings.data && !movies.isPending && entries.length === 0 && (
          <div className="mt-6">
            <p className="text-ink-soft">{t.billboard.empty}</p>
            {nextDay && (
              <button type="button" onClick={() => setDay(nextDay)} className="btn-secondary mt-4">
                {t.billboard.seeDay(formatDay(nextDay))}
              </button>
            )}
          </div>
        )}
        {entries.length > 0 && !movies.isPending && (
          <ul aria-label={t.billboard.caption(formatDay(day))} className="mt-4 border-t border-rule">
            {entries.map((entry, i) => (
              <li
                key={entry.movieId}
                className="flex animate-[row-in_500ms_var(--ease-out)_both] gap-4 border-b border-rule py-5 sm:gap-6"
                style={{ animationDelay: `${i * 60}ms` }}
              >
                <Poster
                  title={entry.title}
                  posterUrl={entry.movie?.posterUrl ?? null}
                  size="md"
                  loading={i < EAGER_POSTERS ? 'eager' : 'lazy'}
                  className="shrink-0"
                />
                <div className="min-w-0 flex-1">
                  <h3 className="font-display text-3xl break-words">{entry.title}</h3>
                  {entry.movie && (
                    <p className="mt-1.5 flex flex-wrap items-center gap-x-3 gap-y-1 text-sm text-ink-soft">
                      <span>{t.billboard.minutes(entry.movie.durationMinutes)}</span>
                      <RatingBadge rating={entry.movie.ageRating} />
                    </p>
                  )}
                  {entry.screenings.some((screening) => screening.isSpectatorDay) && (
                    <p className="mt-1.5 text-sm font-medium">{t.pricing.spectatorDay}</p>
                  )}
                  {entry.movie?.synopsis && (
                    <p className="mt-2 line-clamp-2 max-w-prose text-sm text-ink-soft md:line-clamp-3">
                      {movieSynopsis(entry.movie)}
                    </p>
                  )}
                  <ul aria-label={t.billboard.times(entry.title)} className="mt-4 flex flex-wrap gap-2">
                    {entry.screenings.map((screening) => (
                      <li key={screening.id}>
                        <Link
                          to={`/screenings/${screening.id}`}
                          aria-label={t.billboard.timeLabel(
                            entry.title,
                            formatTime(screening.startsAt),
                            hallName(screening.hallName),
                          )}
                          className="btn-secondary inline-block max-w-44 px-3 py-1.5 text-center"
                        >
                          <span className="font-display text-xl">{formatTime(screening.startsAt)}</span>{' '}
                          <span className="block text-xs font-medium break-words text-ink-soft">
                            {hallName(screening.hallName)}
                          </span>
                        </Link>
                      </li>
                    ))}
                  </ul>
                </div>
              </li>
            ))}
          </ul>
        )}
      </section>
    </div>
  )
}
