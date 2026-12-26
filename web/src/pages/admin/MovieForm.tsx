import { zodResolver } from '@hookform/resolvers/zod'
import { useMutation, useQueryClient } from '@tanstack/react-query'
import { useId, useState } from 'react'
import { useForm } from 'react-hook-form'
import { t } from '../../i18n'
import { useDemo } from '../../lib/demo'
import { clientErrorMessage, humanError, isClientError } from '../../lib/errors'
import { ratingLabel } from '../../lib/ratings'
import { AGE_RATINGS, catalogApi, queryKeys, type Movie, type MovieInput } from '../../lib/catalog'
import { demoMovieSchema, movieSchema, type MovieFormValues } from '../../lib/movieSchema'

interface MovieFormProps {
  movie?: Movie
  onDone: () => void
}

const inputClass = 'field'

export function MovieForm({ movie, onDone }: MovieFormProps) {
  const queryClient = useQueryClient()
  const [serverError, setServerError] = useState<string | null>(null)
  const uid = useId()
  const id = (name: string) => `${uid}-${name}`
  const { publicDemo } = useDemo()

  const {
    register,
    handleSubmit,
    formState: { errors },
  } = useForm<MovieFormValues>({
    resolver: zodResolver(publicDemo ? demoMovieSchema : movieSchema),
    defaultValues: {
      title: movie?.title ?? '',
      synopsis: movie?.synopsis ?? '',
      titleEs: movie?.titleEs ?? '',
      synopsisEs: movie?.synopsisEs ?? '',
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
    onError: (error) => setServerError(isClientError(error) ? clientErrorMessage(error) : humanError(error)),
  })

  const onSubmit = (values: MovieFormValues) => {
    setServerError(null)
    save.mutate({ ...values, posterUrl: values.posterUrl === '' ? null : values.posterUrl })
  }

  const fieldError = (name: keyof MovieFormValues) =>
    errors[name] && (
      <p id={id(`${name}-error`)} className="mt-1 text-sm text-alert">
        {errors[name].message}
      </p>
    )
  const describedBy = (name: keyof MovieFormValues) => (errors[name] ? id(`${name}-error`) : undefined)

  return (
    <form onSubmit={handleSubmit(onSubmit)} noValidate className="space-y-4">
      <p className="text-sm text-ink-soft">{t.movieForm.languagesHint}</p>

      <div>
        <label htmlFor={id('title')} className="text-sm font-medium">
          {t.movieForm.title}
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
          {t.movieForm.synopsis}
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

      <div>
        <label htmlFor={id('titleEs')} className="text-sm font-medium">
          {t.movieForm.titleEs}
        </label>
        <input
          id={id('titleEs')}
          type="text"
          maxLength={200}
          className={inputClass}
          aria-invalid={!!errors.titleEs}
          aria-describedby={describedBy('titleEs')}
          {...register('titleEs')}
        />
        {fieldError('titleEs')}
      </div>

      <div>
        <label htmlFor={id('synopsisEs')} className="text-sm font-medium">
          {t.movieForm.synopsisEs}
        </label>
        <textarea
          id={id('synopsisEs')}
          rows={4}
          maxLength={2000}
          className={inputClass}
          aria-invalid={!!errors.synopsisEs}
          aria-describedby={describedBy('synopsisEs')}
          {...register('synopsisEs')}
        />
        {fieldError('synopsisEs')}
      </div>

      <div className="grid grid-cols-2 gap-4">
        <div>
          <label htmlFor={id('durationMinutes')} className="text-sm font-medium">
            {t.movieForm.duration}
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
            {t.movieForm.ageRating}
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
                {ratingLabel(rating)}
              </option>
            ))}
          </select>
          {fieldError('ageRating')}
        </div>
      </div>

      <div>
        <label htmlFor={id('posterUrl')} className="text-sm font-medium">
          {t.movieForm.posterUrl}
        </label>
        <input
          id={id('posterUrl')}
          type="url"
          placeholder={publicDemo ? '/posters/glass-orchard.svg' : 'https://'}
          className={inputClass}
          aria-invalid={!!errors.posterUrl}
          aria-describedby={describedBy('posterUrl') ?? (publicDemo ? id('posterUrl-hint') : undefined)}
          {...register('posterUrl')}
        />
        {/* The hint and the error are the same sentence, so only one of them shows. */}
        {publicDemo && !errors.posterUrl && (
          <p id={id('posterUrl-hint')} className="mt-1 text-sm text-ink-soft">
            {t.movieForm.errors.posterOwn}
          </p>
        )}
        {fieldError('posterUrl')}
      </div>

      {serverError && (
        <p role="alert" className="alert">
          {serverError}
        </p>
      )}

      <div className="flex justify-end gap-3 pt-2">
        <button type="button" onClick={onDone} className="btn-secondary">
          {t.admin.cancel}
        </button>
        <button type="submit" disabled={save.isPending} className="btn-primary">
          {save.isPending ? t.admin.saving : movie ? t.movieForm.saveChanges : t.movies.add}
        </button>
      </div>
    </form>
  )
}
