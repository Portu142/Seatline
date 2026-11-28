import { useMutation, useQuery, useQueryClient } from '@tanstack/react-query'
import { useState } from 'react'
import { Dialog } from '../../components/Dialog'
import { PosterPlaceholder } from '../../components/PosterPlaceholder'
import { ApiError } from '../../lib/api'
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
    onError: (error) => setDeleteError(error instanceof ApiError ? error.message : 'Could not delete the movie.'),
  })

  const onDelete = (movie: Movie) => {
    if (!window.confirm(`Delete "${movie.title}"? This cannot be undone.`)) return
    setDeleteError(null)
    remove.mutate(movie.id)
  }

  const actionClass = 'rounded-md px-2 py-1 text-sm font-medium hover:text-white'

  return (
    <section aria-labelledby="movies-heading">
      <div className="flex items-center justify-between">
        <h2 id="movies-heading" className="text-xl font-bold text-white">
          Movies
        </h2>
        <button
          type="button"
          onClick={() => setEditing({ kind: 'new' })}
          className="rounded-lg bg-velvet-500 px-4 py-2 text-sm font-semibold text-white hover:bg-velvet-600"
        >
          Add movie
        </button>
      </div>

      {deleteError && (
        <p
          role="alert"
          className="mt-4 rounded-lg border border-velvet-600/50 bg-velvet-600/10 px-3 py-2 text-sm text-velvet-400"
        >
          {deleteError}
        </p>
      )}

      {movies.isPending && (
        <p role="status" className="mt-6 text-ink-400">
          Loading movies…
        </p>
      )}
      {movies.isError && (
        <p role="alert" className="mt-6 text-velvet-400">
          {movies.error.message}
        </p>
      )}
      {movies.data && movies.data.length === 0 && (
        <p className="mt-6 text-ink-400">No movies yet. Add the first one.</p>
      )}
      {movies.data && movies.data.length > 0 && (
        <div className="mt-4 overflow-x-auto">
          <table className="w-full text-left text-sm">
            <caption className="sr-only">Movies in the catalogue</caption>
            <thead className="text-ink-400">
              <tr className="border-b border-ink-800">
                <th scope="col" className="py-2 pr-3 font-medium">
                  <span className="sr-only">Poster</span>
                </th>
                <th scope="col" className="py-2 pr-3 font-medium">
                  Title
                </th>
                <th scope="col" className="py-2 pr-3 font-medium">
                  Duration
                </th>
                <th scope="col" className="py-2 pr-3 font-medium">
                  Rating
                </th>
                <th scope="col" className="py-2 font-medium">
                  <span className="sr-only">Actions</span>
                </th>
              </tr>
            </thead>
            <tbody>
              {movies.data.map((movie) => (
                <tr key={movie.id} className="border-b border-ink-800">
                  <td className="py-2 pr-3">
                    {movie.posterUrl ? (
                      <img src={movie.posterUrl} alt="" className="h-16 w-11 rounded-md object-cover" />
                    ) : (
                      <PosterPlaceholder title={movie.title} />
                    )}
                  </td>
                  <td className="py-2 pr-3 font-medium text-white">{movie.title}</td>
                  <td className="py-2 pr-3">{movie.durationMinutes} min</td>
                  <td className="py-2 pr-3">{movie.ageRating}</td>
                  <td className="py-2 text-right whitespace-nowrap">
                    <button
                      type="button"
                      onClick={() => setEditing({ kind: 'edit', movie })}
                      aria-label={`Edit ${movie.title}`}
                      className={`${actionClass} text-ink-200`}
                    >
                      Edit
                    </button>
                    <button
                      type="button"
                      onClick={() => onDelete(movie)}
                      disabled={remove.isPending}
                      aria-label={`Delete ${movie.title}`}
                      className={`${actionClass} text-velvet-400 disabled:opacity-60`}
                    >
                      Delete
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
        title={editing?.kind === 'edit' ? 'Edit movie' : 'Add movie'}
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
