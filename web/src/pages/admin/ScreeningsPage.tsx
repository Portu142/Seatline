import { useMutation, useQuery, useQueryClient } from '@tanstack/react-query'
import { useState } from 'react'
import { Dialog } from '../../components/Dialog'
import { ApiError } from '../../lib/api'
import { catalogApi, queryKeys, type AdminScreening } from '../../lib/catalog'
import { formatDay, formatTime, nextDays } from '../../lib/dates'
import { ScreeningForm } from './ScreeningForm'

const euro = new Intl.NumberFormat('en-IE', { style: 'currency', currency: 'EUR' })

export function ScreeningsPage() {
  const queryClient = useQueryClient()
  const [days] = useState(() => nextDays(7))
  const [date, setDate] = useState(days[0])
  const [adding, setAdding] = useState(false)
  const [cancelError, setCancelError] = useState<string | null>(null)

  const screenings = useQuery({
    queryKey: queryKeys.adminScreenings(date),
    queryFn: () => catalogApi.adminScreenings(date),
  })

  const cancel = useMutation({
    mutationFn: (id: string) => catalogApi.cancelScreening(id),
    onSuccess: () => queryClient.invalidateQueries({ queryKey: queryKeys.adminScreenings(date) }),
    onError: (error) => setCancelError(error instanceof ApiError ? error.message : 'Could not cancel the screening.'),
  })

  const onCancel = (screening: AdminScreening) => {
    const label = `${screening.movieTitle} at ${formatTime(screening.startsAt)}`
    if (!window.confirm(`Cancel the screening of "${label}"?`)) return
    setCancelError(null)
    cancel.mutate(screening.id)
  }

  const selectDay = (day: string) => {
    setDate(day)
    setCancelError(null)
  }

  return (
    <section aria-labelledby="screenings-heading">
      <div className="flex items-center justify-between">
        <h2 id="screenings-heading" className="text-xl font-bold text-white">
          Screenings
        </h2>
        <button
          type="button"
          onClick={() => setAdding(true)}
          className="rounded-lg bg-velvet-500 px-4 py-2 text-sm font-semibold text-white hover:bg-velvet-600"
        >
          Add screening
        </button>
      </div>

      <div role="group" aria-label="Choose a day" className="mt-4 flex gap-2 overflow-x-auto pb-2">
        {days.map((day) => (
          <button
            key={day}
            type="button"
            aria-pressed={day === date}
            onClick={() => selectDay(day)}
            className={`rounded-lg border px-3 py-2 text-sm font-medium whitespace-nowrap ${
              day === date
                ? 'border-gold-400 bg-ink-800 text-white'
                : 'border-ink-700 text-ink-200 hover:border-gold-400'
            }`}
          >
            {formatDay(day)}
          </button>
        ))}
      </div>

      {cancelError && (
        <p
          role="alert"
          className="mt-4 rounded-lg border border-velvet-600/50 bg-velvet-600/10 px-3 py-2 text-sm text-velvet-400"
        >
          {cancelError}
        </p>
      )}

      {screenings.isPending && (
        <p role="status" className="mt-6 text-ink-400">
          Loading screenings…
        </p>
      )}
      {screenings.isError && (
        <p role="alert" className="mt-6 text-velvet-400">
          {screenings.error.message}
        </p>
      )}
      {screenings.data && screenings.data.length === 0 && (
        <p className="mt-6 text-ink-400">No screenings on {formatDay(date)}. Add one.</p>
      )}
      {screenings.data && screenings.data.length > 0 && (
        <ul className="mt-4 divide-y divide-ink-800 border-y border-ink-800">
          {screenings.data.map((s) => {
            const cancelled = s.status === 'Cancelled'
            return (
              <li key={s.id} className="flex flex-wrap items-center justify-between gap-x-4 gap-y-1 py-3">
                <div className={cancelled ? 'text-ink-400' : undefined}>
                  <p className={`font-medium ${cancelled ? 'line-through' : 'text-white'}`}>{s.movieTitle}</p>
                  <p className="text-sm">
                    {formatTime(s.startsAt)}–{formatTime(s.endsAt)} · {euro.format(s.price)} ·{' '}
                    {cancelled ? 'Cancelled' : `${s.soldSeats} sold · ${s.heldSeats} held`}
                  </p>
                </div>
                {!cancelled && (
                  <button
                    type="button"
                    onClick={() => onCancel(s)}
                    disabled={cancel.isPending}
                    aria-label={`Cancel ${s.movieTitle} at ${formatTime(s.startsAt)}`}
                    className="rounded-md px-2 py-1 text-sm font-medium text-velvet-400 hover:text-white disabled:opacity-60"
                  >
                    Cancel
                  </button>
                )}
              </li>
            )
          })}
        </ul>
      )}

      <Dialog open={adding} onClose={() => setAdding(false)} title="Add screening">
        {adding && <ScreeningForm defaultDate={date} onDone={() => setAdding(false)} />}
      </Dialog>
    </section>
  )
}
