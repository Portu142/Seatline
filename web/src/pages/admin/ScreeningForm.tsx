import { zodResolver } from '@hookform/resolvers/zod'
import { useMutation, useQuery, useQueryClient } from '@tanstack/react-query'
import { useId, useState } from 'react'
import { useForm, useWatch } from 'react-hook-form'
import { z } from 'zod'
import { ApiError } from '../../lib/api'
import { catalogApi, queryKeys } from '../../lib/catalog'
import { formatTime, localToUtcIso, nextDays } from '../../lib/dates'

const CLEANING_GAP_MINUTES = 15

const screeningSchema = z
  .object({
    movieId: z.string().min(1, 'Choose a movie'),
    date: z.string().min(1, 'Choose a date'),
    time: z.string().min(1, 'Choose a start time'),
    price: z.number('Enter a price').min(0.5, 'Price must be at least 0.50').max(50, 'Price must be 50.00 or less'),
  })
  .refine(({ date, time }) => !date || !time || new Date(localToUtcIso(date, time)).getTime() > Date.now(), {
    message: 'Start time must be in the future',
    path: ['time'],
  })

type ScreeningFormValues = z.infer<typeof screeningSchema>

interface ScreeningFormProps {
  /** Date preselected in the form (yyyy-MM-dd). */
  defaultDate: string
  onDone: () => void
}

const inputClass =
  'mt-1 block w-full rounded-lg border border-ink-700 bg-ink-950 px-3 py-2 text-white placeholder:text-ink-400 focus:border-gold-400 focus:outline-none'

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
      setServerError(error instanceof ApiError ? error.message : 'Could not reach the server. Is the API running?'),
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
      <p id={id(`${name}-error`)} className="mt-1 text-sm text-velvet-400">
        {errors[name].message}
      </p>
    )
  const describedBy = (name: keyof ScreeningFormValues) => (errors[name] ? id(`${name}-error`) : undefined)

  if (movies.isPending || auditoriums.isPending) {
    return (
      <p role="status" className="text-ink-400">
        Loading…
      </p>
    )
  }
  if (movies.isError || auditoriums.isError || !auditorium) {
    return (
      <p role="alert" className="text-velvet-400">
        {movies.error?.message ?? auditoriums.error?.message ?? 'No auditorium is configured.'}
      </p>
    )
  }
  if (movies.data.length === 0) {
    return <p className="text-ink-400">Add a movie first, then schedule it here.</p>
  }

  return (
    <form onSubmit={handleSubmit(onSubmit)} noValidate className="space-y-4">
      <div>
        <label htmlFor={id('movieId')} className="text-sm font-medium">
          Movie
        </label>
        <select
          id={id('movieId')}
          className={inputClass}
          aria-invalid={!!errors.movieId}
          aria-describedby={describedBy('movieId')}
          {...register('movieId')}
        >
          <option value="">Choose a movie…</option>
          {movies.data.map((movie) => (
            <option key={movie.id} value={movie.id}>
              {movie.title} ({movie.durationMinutes} min)
            </option>
          ))}
        </select>
        {fieldError('movieId')}
      </div>

      <div className="grid grid-cols-2 gap-4">
        <div>
          <label htmlFor={id('date')} className="text-sm font-medium">
            Date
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
            Start time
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
          Price (€)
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

      <p className="text-sm text-ink-400">
        {auditorium.name}
        {endLabel
          ? ` · ends ${endLabel} (film plus ${CLEANING_GAP_MINUTES} min cleaning)`
          : ' · end time appears once you pick a movie and start time'}
      </p>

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
          disabled={create.isPending}
          className="rounded-lg bg-velvet-500 px-4 py-2 text-sm font-semibold text-white hover:bg-velvet-600 disabled:opacity-60"
        >
          {create.isPending ? 'Saving…' : 'Add screening'}
        </button>
      </div>
    </form>
  )
}
