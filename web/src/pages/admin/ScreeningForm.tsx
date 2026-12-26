import { zodResolver } from '@hookform/resolvers/zod'
import { useMutation, useQuery, useQueryClient } from '@tanstack/react-query'
import { useId, useState } from 'react'
import { useForm, useWatch } from 'react-hook-form'
import { z } from '../../lib/zod'
import { t } from '../../i18n'
import { LoadError } from '../../components/LoadError'
import { ApiError } from '../../lib/api'
import { catalogApi, movieTitle, queryKeys, type AdminScreening, type CreateScreeningInput } from '../../lib/catalog'
import { clientErrorMessage, humanError, isClientError } from '../../lib/errors'
import { cinemaDays, cinemaFields, cinemaToUtcIso } from '../../lib/dates'
import { hallName } from '../../lib/hallNames'

const CLEANING_GAP_MINUTES = 15

/**
 * With sales, a screening moves only while it and its new time are at least this far away; the server decides.
 * Mirrors the server's `Cancellation:Window` (2 hours) and the copy says 2 hours: change them together.
 */
const MOVE_WINDOW_MS = 2 * 3_600_000

const formErrors = t.screeningForm.errors

const screeningSchema = z
  .object({
    movieId: z.string().min(1, formErrors.movie),
    date: z.string().min(1, formErrors.date),
    time: z.string().min(1, formErrors.time),
    price: z.number(formErrors.priceMissing).min(0.5, formErrors.priceTooLow).max(50, formErrors.priceTooHigh),
  })
  .refine(({ date, time }) => !date || !time || new Date(cinemaToUtcIso(date, time)).getTime() > Date.now(), {
    message: formErrors.past,
    path: ['time'],
  })

type ScreeningFormValues = z.infer<typeof screeningSchema>

interface ScreeningFormProps {
  /** Date preselected in the form (yyyy-MM-dd). */
  defaultDate: string
  /** The screening to edit; the form creates one when it is left out. */
  screening?: AdminScreening
  /** Called once the change is saved; an edit passes the status line to show. */
  onDone: (status?: string) => void
}

const inputClass = 'field'

const refusals: Record<string, string> = {
  screening_started: t.screeningForm.refusals.screening_started,
  screening_cancelled: t.screeningForm.refusals.screening_cancelled,
  has_sales: t.screeningForm.refusals.has_sales,
  sale_in_progress: t.screeningForm.refusals.sale_in_progress,
  too_close: t.screeningForm.tooClose,
}

function editFailure(error: unknown, hall: string): string {
  if (!isClientError(error)) return humanError(error)
  const reason = typeof error.body?.reason === 'string' ? error.body.reason : null
  if (error.status === 409 && reason === 'overlap') return t.screeningForm.overlap(hall)
  if (error.status === 409 && reason && refusals[reason]) return refusals[reason]
  return error.status === 409 ? t.screeningForm.refusals.unknown : clientErrorMessage(error)
}

/** The API refuses to schedule in a hall that is not active or no longer exists, with a 400 on its field. */
function isHallRefused(error: unknown): boolean {
  const errors = error instanceof ApiError && error.status === 400 ? error.body?.errors : null
  return typeof errors === 'object' && errors !== null && 'AuditoriumId' in errors
}

export function ScreeningForm({ defaultDate, screening, onDone }: ScreeningFormProps) {
  const queryClient = useQueryClient()
  const [serverError, setServerError] = useState<string | null>(null)
  const [now] = useState(() => Date.now())
  const uid = useId()
  const id = (name: string) => `${uid}-${name}`
  const today = cinemaDays(1)[0]

  const movies = useQuery({ queryKey: queryKeys.movies, queryFn: catalogApi.movies })
  const auditoriums = useQuery({
    queryKey: queryKeys.auditoriums,
    queryFn: catalogApi.auditoriums,
    enabled: !screening,
  })
  /** Where a new screening can go. */
  const halls = auditoriums.data?.filter((a) => a.active) ?? []
  /** The hall somebody chose, or the one the server refused, which has to be chosen again. */
  const [choice, setChoice] = useState<{ id: string; name: string; refused?: boolean } | null>(null)
  // The first hall is only the default: once there is a choice, a hall that is gone is never swapped for another.
  // A screening never changes hall, so editing takes its own, also when that hall is no longer active.
  const hall = screening
    ? { id: screening.auditoriumId, name: screening.hallName }
    : choice
      ? halls.find((a) => a.id === choice.id && !choice.refused)
      : halls[0]

  /** Seats sold or held, or buyers: the film stays. */
  const hasSales = !!screening && screening.soldSeats + screening.heldSeats + screening.paidOrders > 0
  const hasBuyers = !!screening && screening.paidOrders > 0

  const {
    register,
    handleSubmit,
    control,
    formState: { errors },
  } = useForm<ScreeningFormValues>({
    resolver: zodResolver(screeningSchema),
    defaultValues: screening
      ? { movieId: screening.movieId, ...cinemaFields(screening.startsAt), price: screening.price }
      : { movieId: '', date: defaultDate, time: '', price: 8.5 },
  })

  const [movieId, date, time, price] = useWatch({ control, name: ['movieId', 'date', 'time', 'price'] })
  const selectedMovie = movies.data?.find((m) => m.id === movieId)

  let endLabel: string | null = null
  if (selectedMovie && date && time) {
    const start = new Date(cinemaToUtcIso(date, time))
    if (!Number.isNaN(start.getTime())) {
      const end = new Date(start.getTime() + (selectedMovie.durationMinutes + CLEANING_GAP_MINUTES) * 60_000)
      endLabel = cinemaFields(end.toISOString()).time
    }
  }

  const original = screening ? cinemaFields(screening.startsAt) : null
  const timeChanged = !!original && !!date && !!time && (date !== original.date || time !== original.time)
  const newStart = date && time ? new Date(cinemaToUtcIso(date, time)).getTime() : Number.NaN
  const tooClose =
    hasBuyers &&
    timeChanged &&
    (newStart - now < MOVE_WINDOW_MS || new Date(screening.startsAt).getTime() - now < MOVE_WINDOW_MS)
  const priceChanged = !!screening && Number.isFinite(price) && price !== screening.price
  const toTell = screening ? screening.paidOrders - screening.buyersWithoutEmail : 0

  const save = useMutation({
    mutationFn: ({ input }: { input: CreateScreeningInput; shownHall: string }) => {
      if (!screening) return catalogApi.createScreening(input)
      const { movieId, startsAt, price } = input
      return catalogApi.updateScreening(screening.id, { movieId, startsAt, price })
    },
    onSuccess: async (data, { input }) => {
      const dates = new Set([defaultDate, cinemaFields(input.startsAt).date])
      if (screening) dates.add(cinemaFields(screening.startsAt).date)
      await Promise.all(
        [...dates].map((d) => queryClient.invalidateQueries({ queryKey: queryKeys.adminScreenings(d) })),
      )
      if (!screening) onDone()
      else {
        // The server counts the notices it wrote; the list snapshot is only the fallback.
        const told = 'notified' in data && typeof data.notified === 'number' ? data.notified : toTell
        onDone(timeChanged && told > 0 ? t.screenings.savedTold(told) : t.screenings.saved)
      }
    },
    onError: async (error, { input, shownHall }) => {
      if (!screening && isHallRefused(error)) {
        const name = halls.find((a) => a.id === input.auditoriumId)?.name ?? shownHall
        setChoice({ id: input.auditoriumId, name, refused: true })
        void queryClient.invalidateQueries({ queryKey: queryKeys.auditoriums })
        return
      }
      if (error instanceof ApiError && error.status === 409) {
        // The row behind the form is stale (it started, was cancelled, sold): show what the server sees now.
        await queryClient.invalidateQueries({ queryKey: queryKeys.allAdminScreenings })
      }
      setServerError(
        screening
          ? editFailure(error, shownHall)
          : isClientError(error)
            ? error.status === 409
              ? t.screeningForm.overlap(shownHall)
              : clientErrorMessage(error)
            : humanError(error),
      )
    },
  })

  const onSubmit = (values: ScreeningFormValues) => {
    if (!hall) {
      document.getElementById(id('hall'))?.focus()
      return
    }
    if (screening && hasBuyers && timeChanged) {
      const question = t.screenings.confirmMove(
        screening.soldSeats,
        screening.paidOrders,
        toTell,
        screening.buyersWithoutEmail,
      )
      if (!window.confirm(question)) return
    }
    setServerError(null)
    save.mutate({
      input: {
        movieId: screening && hasSales ? screening.movieId : values.movieId,
        auditoriumId: hall.id,
        startsAt: screening && !timeChanged ? screening.startsAt : cinemaToUtcIso(values.date, values.time),
        price: values.price,
      },
      shownHall: hallName(hall.name),
    })
  }

  const fieldError = (name: keyof ScreeningFormValues) =>
    errors[name] && (
      <p id={id(`${name}-error`)} className="mt-1 text-sm text-alert">
        {errors[name].message}
      </p>
    )
  const describedBy = (name: keyof ScreeningFormValues) => (errors[name] ? id(`${name}-error`) : undefined)

  if (movies.isPending || (!screening && auditoriums.isPending)) {
    return (
      <p role="status" className="text-ink-soft">
        {t.admin.loading}
      </p>
    )
  }
  // Only without data: a list that cannot be read again must not take away what has been typed.
  const failed = [movies, ...(screening ? [] : [auditoriums])].filter((query) => !query.data)
  if (!movies.data || failed.length > 0) {
    return (
      <LoadError
        className="text-alert"
        error={failed[0].error}
        onRetry={() => failed.forEach((query) => void query.refetch())}
      />
    )
  }
  if (!screening && halls.length === 0) {
    return (
      <p role="alert" className="text-alert">
        {t.screeningForm.noAuditorium}
      </p>
    )
  }
  if (movies.data.length === 0) {
    return <p className="text-ink-soft">{t.screeningForm.noMovies}</p>
  }

  const shownHall = hall && hallName(hall.name)
  const timeDescribedBy = [describedBy('time'), tooClose ? id('time-too-close') : undefined].filter(Boolean).join(' ')

  return (
    <form onSubmit={handleSubmit(onSubmit)} noValidate className="space-y-4">
      <div>
        <label htmlFor={id('movieId')} className="text-sm font-medium">
          {t.screeningForm.movie}
        </label>
        <select
          id={id('movieId')}
          className={inputClass}
          disabled={hasSales}
          aria-invalid={!!errors.movieId}
          aria-describedby={hasSales ? id('movieId-locked') : describedBy('movieId')}
          {...register('movieId')}
        >
          <option value="">{t.screeningForm.chooseMovie}</option>
          {movies.data.map((movie) => (
            <option key={movie.id} value={movie.id}>
              {movieTitle(movie)} ({t.movies.minutes(movie.durationMinutes)})
            </option>
          ))}
        </select>
        {hasSales && (
          <p id={id('movieId-locked')} className="mt-1 text-sm text-ink-soft">
            {t.screeningForm.movieLocked}
          </p>
        )}
        {fieldError('movieId')}
      </div>

      {screening || (halls.length === 1 && !choice) ? (
        <dl>
          <dt className="text-sm font-medium">{t.halls.label}</dt>
          <dd className="mt-1 break-words">{shownHall}</dd>
        </dl>
      ) : (
        <div>
          <label htmlFor={id('hall')} className="text-sm font-medium">
            {t.halls.label}
          </label>
          <select
            id={id('hall')}
            className={inputClass}
            value={hall?.id ?? ''}
            onChange={(event) => setChoice(halls.find((a) => a.id === event.target.value) ?? null)}
            disabled={save.isPending}
            aria-invalid={!hall}
            aria-describedby={hall ? undefined : id('hall-error')}
          >
            {!hall && (
              <option value="" disabled>
                {t.screeningForm.chooseHall}
              </option>
            )}
            {halls.map((a) => (
              <option key={a.id} value={a.id}>
                {hallName(a.name)}
              </option>
            ))}
          </select>
          {!hall && choice && (
            <p id={id('hall-error')} role="alert" className="mt-1 text-sm text-alert">
              {t.screeningForm.hallRefused(hallName(choice.name))}
            </p>
          )}
        </div>
      )}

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
            aria-invalid={!!errors.time || tooClose}
            aria-describedby={timeDescribedBy || undefined}
            {...register('time')}
          />
          {fieldError('time')}
        </div>
      </div>
      {tooClose && (
        <p id={id('time-too-close')} className="text-sm text-alert">
          {t.screeningForm.tooClose}
        </p>
      )}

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
          aria-describedby={errors.price ? id('price-error') : hasBuyers && priceChanged ? id('price-note') : undefined}
          {...register('price', { valueAsNumber: true })}
        />
        {hasBuyers && priceChanged && (
          <p id={id('price-note')} className="mt-1 text-sm text-ink-soft">
            {t.screeningForm.priceNote}
          </p>
        )}
        {fieldError('price')}
      </div>

      {shownHall && (
        <p className="text-sm text-ink-soft">
          {endLabel
            ? t.screeningForm.endsAt(shownHall, endLabel, CLEANING_GAP_MINUTES)
            : t.screeningForm.endPending(shownHall)}
        </p>
      )}

      {serverError && (
        <p role="alert" className="alert">
          {serverError}
        </p>
      )}

      <div className="flex justify-end gap-3 pt-2">
        <button type="button" onClick={() => onDone()} className="btn-secondary">
          {t.admin.cancel}
        </button>
        <button type="submit" disabled={save.isPending || tooClose} className="btn-primary">
          {save.isPending ? t.admin.saving : screening ? t.screeningForm.save : t.screenings.add}
        </button>
      </div>
    </form>
  )
}
