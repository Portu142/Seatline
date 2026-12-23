import { useMutation, useQuery, useQueryClient } from '@tanstack/react-query'
import { useState } from 'react'
import { Dialog } from '../../components/Dialog'
import { Poster } from '../../components/Poster'
import { t } from '../../i18n'
import { LoadError } from '../../components/LoadError'
import { ratingLabel } from '../../lib/ratings'
import { catalogApi, movieTitle, queryKeys, type Movie } from '../../lib/catalog'
import { clientErrorMessage, humanError, isClientError } from '../../lib/errors'
import { MovieForm } from './MovieForm'

type Editing = { kind: 'new' } | { kind: 'edit'; movie: Movie } | null

export function MoviesPage() {
  const queryClient = useQueryClient()
  const [editing, setEditing] = useState<Editing>(null)
  const [deleteError, setDeleteError] = useState<string | null>(null)

  const movies = useQuery({ queryKey: queryKeys.movies, queryFn: catalogApi.movies })

  const remove = useMutation({
    mutationFn: (id: string) => catalogApi.deleteMovie(id),
    onSuccess: () => queryClient.invalidateQueries({ queryKey: queryKeys.movies }),
    onError: (error) =>
      setDeleteError(
        isClientError(error)
          ? error.status === 409
            ? t.movies.hasScreenings
            : clientErrorMessage(error)
          : humanError(error),
      ),
  })

  const onDelete = (movie: Movie) => {
    if (!window.confirm(t.movies.confirmDelete(movieTitle(movie)))) return
    setDeleteError(null)
    remove.mutate(movie.id)
  }

  const actionClass = 'rounded-md px-2 py-1 text-sm font-medium hover:text-ink'
  const actions = (movie: Movie) => (
    <>
      <button
        type="button"
        onClick={() => setEditing({ kind: 'edit', movie })}
        aria-label={t.movies.editLabel(movieTitle(movie))}
        className={`${actionClass} text-ink`}
      >
        {t.movies.editAction}
      </button>
      <button
        type="button"
        onClick={() => onDelete(movie)}
        disabled={remove.isPending}
        aria-label={t.movies.deleteLabel(movieTitle(movie))}
        className={`${actionClass} text-alert disabled:opacity-60`}
      >
        {t.movies.deleteAction}
      </button>
    </>
  )

  return (
    <section aria-labelledby="movies-heading">
      <div className="flex items-center justify-between">
        <h2 id="movies-heading" className="font-display text-4xl">
          {t.admin.movies}
        </h2>
        <button type="button" onClick={() => setEditing({ kind: 'new' })} className="btn-primary">
          {t.movies.add}
        </button>
      </div>

      {deleteError && (
        <p role="alert" className="mt-4 alert">
          {deleteError}
        </p>
      )}

      {movies.isPending && (
        <p role="status" className="mt-6 text-ink-soft">
          {t.movies.loading}
        </p>
      )}
      {movies.isError && (
        <LoadError className="mt-6 text-alert" error={movies.error} onRetry={() => void movies.refetch()} />
      )}
      {movies.data && movies.data.length === 0 && <p className="mt-6 text-ink-soft">{t.movies.empty}</p>}
      {movies.data && movies.data.length > 0 && (
        <>
          <ul className="mt-4 divide-y divide-rule border-y border-rule md:hidden" aria-label={t.movies.caption}>
            {movies.data.map((movie) => (
              <li key={movie.id} className="flex items-center gap-3 py-3">
                <Poster title={movieTitle(movie)} posterUrl={movie.posterUrl} size="sm" />
                <div className="min-w-0 flex-1">
                  <p className="font-medium text-ink">{movieTitle(movie)}</p>
                  <p className="text-sm text-ink-soft">
                    {t.movies.minutes(movie.durationMinutes)}
                    {' · '}
                    {ratingLabel(movie.ageRating)}
                  </p>
                  <div className="-ml-2 mt-1">{actions(movie)}</div>
                </div>
              </li>
            ))}
          </ul>
          <table className="mt-4 hidden w-full text-left text-sm md:table">
            <caption className="sr-only">{t.movies.caption}</caption>
            <thead className="text-ink-soft">
              <tr className="border-b border-rule">
                <th scope="col" className="py-2 pr-3 font-medium">
                  <span className="sr-only">{t.movies.poster}</span>
                </th>
                <th scope="col" className="py-2 pr-3 font-medium">
                  {t.movies.titleColumn}
                </th>
                <th scope="col" className="py-2 pr-3 font-medium">
                  {t.movies.duration}
                </th>
                <th scope="col" className="py-2 pr-3 font-medium">
                  {t.movies.rating}
                </th>
                <th scope="col" className="py-2 font-medium">
                  <span className="sr-only">{t.admin.actions}</span>
                </th>
              </tr>
            </thead>
            <tbody>
              {movies.data.map((movie) => (
                <tr key={movie.id} className="border-b border-rule">
                  <td className="py-2 pr-3">
                    <Poster title={movieTitle(movie)} posterUrl={movie.posterUrl} size="sm" />
                  </td>
                  <td className="py-2 pr-3 font-medium text-ink">{movieTitle(movie)}</td>
                  <td className="py-2 pr-3">{t.movies.minutes(movie.durationMinutes)}</td>
                  <td className="py-2 pr-3">{ratingLabel(movie.ageRating)}</td>
                  <td className="py-2 text-right whitespace-nowrap">{actions(movie)}</td>
                </tr>
              ))}
            </tbody>
          </table>
        </>
      )}

      <Dialog
        open={editing !== null}
        onClose={() => setEditing(null)}
        title={editing?.kind === 'edit' ? t.movies.edit : t.movies.add}
      >
        {editing && (
          <MovieForm
            key={editing.kind === 'edit' ? editing.movie.id : 'new'}
            movie={editing.kind === 'edit' ? editing.movie : undefined}
            onDone={() => setEditing(null)}
          />
        )}
      </Dialog>
    </section>
  )
}
