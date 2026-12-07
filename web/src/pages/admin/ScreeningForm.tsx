import { zodResolver } from '@hookform/resolvers/zod'
import { useMutation, useQuery, useQueryClient } from '@tanstack/react-query'
import { useId, useState } from 'react'
import { useForm, useWatch } from 'react-hook-form'
import { z } from 'zod'
import { t } from '../../i18n'
import { LoadError } from '../../components/LoadError'
import { catalogApi, movieTitle, queryKeys } from '../../lib/catalog'
import { clientErrorMessage, humanError, isClientError } from '../../lib/errors'
import { formatTime, localToUtcIso, nextDays } from '../../lib/dates'

const CLEANING_GAP_MINUTES = 15

const formErrors = t.screeningForm.errors

const screeningSchema = z
  .object({
    movieId: z.string().min(1, formErrors.movie),
    date: z.string().min(1, formErrors.date),
    time: z.string().min(1, formErrors.time),
    price: z.number(formErrors.priceMissing).min(0.5, formErrors.priceTooLow).max(50, formErrors.priceTooHigh),
  })
  .refine(({ date, time }) => !date || !time || new Date(localToUtcIso(date, time)).getTime() > Date.now(), {
    message: formErrors.past,
    path: ['time'],
  })

type ScreeningFormValues = z.infer<typeof screeningSchema>

interface ScreeningFormProps {
  /** Date preselected in the form (yyyy-MM-dd). */
  defaultDate: string
  onDone: () => void
}

const inputClass = 'field'

export function ScreeningForm({ defaultDate, onDone }: ScreeningFormProps) {
  const queryClient = useQueryClient()
  const [serverError, setServerError] = useState<string | null>(null)
  const uid = useId()
  const id = (name: string) => `${uid}-${name}`
  const today = nextDays(1)[0]

  const movies = useQuery({ queryKey: queryKeys.movies, queryFn: catalogApi.movies })
  const auditoriums = useQuery({ queryKey: queryKeys.auditoriums, queryFn: catalogApi.auditoriums })
  const auditorium = auditoriums.data?.[0]

  const {
    register,
    handleSubmit,
    control,
    formState: { errors },
  } = useForm<ScreeningFormValues>({
    resolver: zodResolver(screeningSchema),
    defaultValues: { movieId: '', date: defaultDate, time: '', price: 8.5 },
  })

  const [movieId, date, time] = useWatch({ control, name: ['movieId', 'date', 'time'] })
  const selectedMovie = movies.data?.find((m) => m.id === movieId)

  let endLabel: string | null = null
  if (selectedMovie && date && time) {
    const start = new Date(localToUtcIso(date, time))
    if (!Number.isNaN(start.getTime())) {
      const end = new Date(start.getTime() + (selectedMovie.durationMinutes + CLEANING_GAP_MINUTES) * 60_000)
      endLabel = formatTime(end.toISOString())
    }
  }

  const create = useMutation({
    mutationFn: catalogApi.createScreening,
    onSuccess: async (_data, input) => {
      const createdDate = nextDays(1, new Date(input.startsAt))[0]
      const dates = new Set([defaultDate, createdDate])
      await Promise.all(
        [...dates].map((d) => queryClient.invalidateQueries({ queryKey: queryKeys.adminScreenings(d) })),
      )
      onDone()
    },
    onError: (error) =>
      setServerError(
        isClientError(error) ? (error.status === 409 ? t.screeningForm.overlap : clientErrorMessage(error)) : humanError(error),
      ),
  })

  const onSubmit = (values: ScreeningFormValues) => {
    if (!auditorium) return
    setServerError(null)
    create.mutate({
      movieId: values.movieId,
      auditoriumId: auditorium.id,
      startsAt: localToUtcIso(values.date, values.time),
      price: values.price,
    })
  }

  const fieldError = (name: keyof ScreeningFormValues) =>
    errors[name] && (
      <p id={id(`${name}-error`)} className="mt-1 text-sm text-alert">
        {errors[name].message}
      </p>
    )
  const describedBy = (name: keyof ScreeningFormValues) => (errors[name] ? id(`${name}-error`) : undefined)

  const hallName = auditorium ? t.screeningForm.hallName(auditorium.name) : ''

  if (movies.isPending || auditoriums.isPending) {
    return (
      <p role="status" className="text-ink-soft">
        {t.admin.loading}
      </p>
    )
  }
  if (movies.isError || auditoriums.isError) {
    return <LoadError className="text-alert" error={movies.error ?? auditoriums.error} />
  }
  if (!auditorium) {
    return (
      <p role="alert" className="text-alert">
        {t.screeningForm.noAuditorium}
      </p>
    )
  }
  if (movies.data.length === 0) {
    return <p className="text-ink-soft">{t.screeningForm.noMovies}</p>
  }

  return (
    <form onSubmit={handleSubmit(onSubmit)} noValidate className="space-y-4">
      <div>
        <label htmlFor={id('movieId')} className="text-sm font-medium">
          {t.screeningForm.movie}
        </label>
        <select
          id={id('movieId')}
          className={inputClass}
          aria-invalid={!!errors.movieId}
          aria-describedby={describedBy('movieId')}
          {...register('movieId')}
        >
          <option value="">{t.screeningForm.chooseMovie}</option>
          {movies.data.map((movie) => (
            <option key={movie.id} value={movie.id}>
              {movieTitle(movie)} ({t.movies.minutes(movie.durationMinutes)})
            </option>
          ))}
        </select>
        {fieldError('movieId')}
      </div>

      <div className="grid grid-cols-2 gap-4">
        <div>
          <label htmlFor={id('date')} className="text-sm font-medium">
            {t.screeningForm.date}
          </label>
          <input
            id={id('date')}
            type="date"
            min={today}
            className={inputClass}
            aria-invalid={!!errors.date}
            aria-describedby={describedBy('date')}
            {...register('date')}
          />
          {fieldError('date')}
        </div>
        <div>
          <label htmlFor={id('time')} className="text-sm font-medium">
            {t.screeningForm.startTime}
          </label>
          <input
            id={id('time')}
            type="time"
            className={inputClass}
            aria-invalid={!!errors.time}
            aria-describedby={describedBy('time')}
            {...register('time')}
          />
          {fieldError('time')}
        </div>
      </div>

      <div>
        <label htmlFor={id('price')} className="text-sm font-medium">
          {t.screeningForm.price}
        </label>
        <input
          id={id('price')}
          type="number"
          inputMode="decimal"
          step="0.01"
          min={0.5}
          max={50}
          className={inputClass}
          aria-invalid={!!errors.price}
          aria-describedby={describedBy('price')}
          {...register('price', { valueAsNumber: true })}
        />
        {fieldError('price')}
      </div>

      <p className="text-sm text-ink-soft">
        {endLabel
          ? t.screeningForm.endsAt(hallName, endLabel, CLEANING_GAP_MINUTES)
          : t.screeningForm.endPending(hallName)}
      </p>

      {serverError && (
        <p role="alert" className="alert">
          {serverError}
        </p>
      )}

      <div className="flex justify-end gap-3 pt-2">
        <button type="button" onClick={onDone} className="btn-secondary">
          {t.admin.cancel}
        </button>
        <button type="submit" disabled={create.isPending} className="btn-primary">
          {create.isPending ? t.admin.saving : t.screenings.add}
        </button>
      </div>
    </form>
  )
}
