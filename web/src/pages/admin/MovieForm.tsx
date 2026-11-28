import { zodResolver } from '@hookform/resolvers/zod'
import { useMutation, useQueryClient } from '@tanstack/react-query'
import { useId, useState } from 'react'
import { useForm } from 'react-hook-form'
import { ApiError } from '../../lib/api'
import {
  AGE_RATINGS,
  catalogApi,
  movieSchema,
  queryKeys,
  type Movie,
  type MovieFormValues,
  type MovieInput,
} from '../../lib/catalog'

interface MovieFormProps {
  movie?: Movie
  onDone: () => void
}

const inputClass =
  'mt-1 block w-full rounded-lg border border-ink-700 bg-ink-950 px-3 py-2 text-white placeholder:text-ink-400 focus:border-gold-400 focus:outline-none'

export function MovieForm({ movie, onDone }: MovieFormProps) {
  const queryClient = useQueryClient()
  const [serverError, setServerError] = useState<string | null>(null)
  const uid = useId()
  const id = (name: string) => `${uid}-${name}`

  const {
    register,
    handleSubmit,
    formState: { errors },
  } = useForm<MovieFormValues>({
    resolver: zodResolver(movieSchema),
    defaultValues: {
      title: movie?.title ?? '',
      synopsis: movie?.synopsis ?? '',
      durationMinutes: movie?.durationMinutes,
      ageRating: movie?.ageRating ?? 'TP',
      posterUrl: movie?.posterUrl ?? '',
    },
  })

  const save = useMutation({
    mutationFn: (input: MovieInput) =>
      movie ? catalogApi.updateMovie(movie.id, input) : catalogApi.createMovie(input),
    onSuccess: async () => {
      await queryClient.invalidateQueries({ queryKey: queryKeys.movies })
      onDone()
    },
    onError: (error) =>
      setServerError(error instanceof ApiError ? error.message : 'Could not reach the server. Is the API running?'),
  })

  const onSubmit = (values: MovieFormValues) => {
    setServerError(null)
    save.mutate({ ...values, posterUrl: values.posterUrl === '' ? null : values.posterUrl })
  }

  const fieldError = (name: keyof MovieFormValues) =>
    errors[name] && (
      <p id={id(`${name}-error`)} className="mt-1 text-sm text-velvet-400">
        {errors[name].message}
      </p>
    )
  const describedBy = (name: keyof MovieFormValues) => (errors[name] ? id(`${name}-error`) : undefined)

  return (
    <form onSubmit={handleSubmit(onSubmit)} noValidate className="space-y-4">
      <div>
        <label htmlFor={id('title')} className="text-sm font-medium">
          Title
        </label>
        <input
          id={id('title')}
          type="text"
          maxLength={200}
          className={inputClass}
          aria-invalid={!!errors.title}
          aria-describedby={describedBy('title')}
          {...register('title')}
        />
        {fieldError('title')}
      </div>

      <div>
        <label htmlFor={id('synopsis')} className="text-sm font-medium">
          Synopsis
        </label>
        <textarea
          id={id('synopsis')}
          rows={4}
          maxLength={2000}
          className={inputClass}
          aria-invalid={!!errors.synopsis}
          aria-describedby={describedBy('synopsis')}
          {...register('synopsis')}
        />
        {fieldError('synopsis')}
      </div>

      <div className="grid grid-cols-2 gap-4">
        <div>
          <label htmlFor={id('durationMinutes')} className="text-sm font-medium">
            Duration (minutes)
          </label>
          <input
            id={id('durationMinutes')}
            type="number"
            inputMode="numeric"
            min={1}
            max={400}
            className={inputClass}
            aria-invalid={!!errors.durationMinutes}
            aria-describedby={describedBy('durationMinutes')}
            {...register('durationMinutes', { valueAsNumber: true })}
          />
          {fieldError('durationMinutes')}
        </div>
        <div>
          <label htmlFor={id('ageRating')} className="text-sm font-medium">
            Age rating
          </label>
          <select
            id={id('ageRating')}
            className={inputClass}
            aria-invalid={!!errors.ageRating}
            aria-describedby={describedBy('ageRating')}
            {...register('ageRating')}
          >
            {AGE_RATINGS.map((rating) => (
              <option key={rating} value={rating}>
                {rating}
              </option>
            ))}
          </select>
          {fieldError('ageRating')}
        </div>
      </div>

      <div>
        <label htmlFor={id('posterUrl')} className="text-sm font-medium">
          Poster URL (optional)
        </label>
        <input
          id={id('posterUrl')}
          type="url"
          placeholder="https://"
          className={inputClass}
          aria-invalid={!!errors.posterUrl}
          aria-describedby={describedBy('posterUrl')}
          {...register('posterUrl')}
        />
        {fieldError('posterUrl')}
      </div>

      {serverError && (
        <p
          role="alert"
          className="rounded-lg border border-velvet-600/50 bg-velvet-600/10 px-3 py-2 text-sm text-velvet-400"
        >
          {serverError}
        </p>
      )}

      <div className="flex justify-end gap-3 pt-2">
        <button
          type="button"
          onClick={onDone}
          className="rounded-lg border border-ink-700 px-4 py-2 text-sm font-medium hover:border-gold-400"
        >
          Cancel
        </button>
        <button
          type="submit"
          disabled={save.isPending}
          className="rounded-lg bg-velvet-500 px-4 py-2 text-sm font-semibold text-white hover:bg-velvet-600 disabled:opacity-60"
        >
          {save.isPending ? 'Saving…' : movie ? 'Save changes' : 'Add movie'}
        </button>
      </div>
    </form>
  )
}
