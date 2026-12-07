import { useMutation, useQuery, useQueryClient } from '@tanstack/react-query'
import { useState } from 'react'
import { Dialog } from '../../components/Dialog'
import { PosterPlaceholder } from '../../components/PosterPlaceholder'
import { t } from '../../i18n'
import { LoadError } from '../../components/LoadError'
import { ApiError } from '../../lib/api'
import { ratingLabel } from '../../lib/ratings'
import { catalogApi, queryKeys, type Movie } from '../../lib/catalog'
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
        error instanceof ApiError
          ? error.status === 409
            ? t.movies.hasScreenings
            : error.message
          : t.movies.deleteFailed,
      ),
  })

  const onDelete = (movie: Movie) => {
    if (!window.confirm(t.movies.confirmDelete(movie.title))) return
    setDeleteError(null)
    remove.mutate(movie.id)
  }

  const actionClass = 'rounded-md px-2 py-1 text-sm font-medium hover:text-ink'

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
        <div className="mt-4 overflow-x-auto">
          <table className="w-full text-left text-sm">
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
                    {movie.posterUrl ? (
                      <img src={movie.posterUrl} alt="" className="h-16 w-11 rounded-md object-cover" />
                    ) : (
                      <PosterPlaceholder title={movie.title} />
                    )}
                  </td>
                  <td className="py-2 pr-3 font-medium text-ink">{movie.title}</td>
                  <td className="py-2 pr-3">{t.movies.minutes(movie.durationMinutes)}</td>
                  <td className="py-2 pr-3">{ratingLabel(movie.ageRating)}</td>
                  <td className="py-2 text-right whitespace-nowrap">
                    <button
                      type="button"
                      onClick={() => setEditing({ kind: 'edit', movie })}
                      aria-label={t.movies.editLabel(movie.title)}
                      className={`${actionClass} text-ink`}
                    >
                      {t.movies.editAction}
                    </button>
                    <button
                      type="button"
                      onClick={() => onDelete(movie)}
                      disabled={remove.isPending}
                      aria-label={t.movies.deleteLabel(movie.title)}
                      className={`${actionClass} text-alert disabled:opacity-60`}
                    >
                      {t.movies.deleteAction}
                    </button>
                  </td>
                </tr>
              ))}
            </tbody>
          </table>
        </div>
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
