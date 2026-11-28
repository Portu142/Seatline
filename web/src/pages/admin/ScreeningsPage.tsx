import { useMutation, useQuery, useQueryClient } from '@tanstack/react-query'
import { useState } from 'react'
import { Dialog } from '../../components/Dialog'
import { ApiError } from '../../lib/api'
import { catalogApi, queryKeys, type AdminScreening } from '../../lib/catalog'
import { formatDay, formatTime, nextDays } from '../../lib/dates'
import { ScreeningForm } from './ScreeningForm'

const euro = new Intl.NumberFormat('en-IE', { style: 'currency', currency: 'EUR' })

/** The MVP has one hall of 10 rows × 20 seats; the sold bar is measured against it. */
const HALL_SEATS = 200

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
        <h2 id="screenings-heading" className="font-display text-4xl">
          Screenings
        </h2>
        <button type="button" onClick={() => setAdding(true)} className="btn-primary">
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
            className={`rounded px-3.5 py-2 text-sm font-medium whitespace-nowrap transition-colors duration-200 ${
              day === date ? 'bg-ink text-paper' : 'text-ink-soft hover:text-ink'
            }`}
          >
            {formatDay(day)}
          </button>
        ))}
      </div>

      {cancelError && (
        <p role="alert" className="mt-4 alert">
          {cancelError}
        </p>
      )}

      {screenings.isPending && (
        <p role="status" className="mt-6 text-ink-soft">
          Loading screenings…
        </p>
      )}
      {screenings.isError && (
        <p role="alert" className="mt-6 text-alert">
          {screenings.error.message}
        </p>
      )}
      {screenings.data && screenings.data.length === 0 && (
        <p className="mt-6 text-ink-soft">No screenings on {formatDay(date)}. Add one.</p>
      )}
      {screenings.data && screenings.data.length > 0 && (
        <div className="mt-4 overflow-x-auto">
          <table className="w-full text-left">
            <caption className="sr-only">Screenings on {formatDay(date)}</caption>
            <thead className="text-sm text-ink-soft">
              <tr className="border-b border-rule">
                <th scope="col" className="py-2 pr-4 font-medium">
                  Time
                </th>
                <th scope="col" className="py-2 pr-4 font-medium">
                  Movie
                </th>
                <th scope="col" className="hidden py-2 pr-4 font-medium sm:table-cell">
                  Price
                </th>
                <th scope="col" className="py-2 pr-4 font-medium">
                  Seats
                </th>
                <th scope="col" className="py-2 font-medium">
                  <span className="sr-only">Actions</span>
                </th>
              </tr>
            </thead>
            <tbody>
              {screenings.data.map((s) => {
                const cancelled = s.status === 'Cancelled'
                const struck = cancelled ? 'text-ink-soft line-through decoration-1' : ''
                return (
                  <tr key={s.id} className="border-b border-rule">
                    <td className={`py-3.5 pr-4 whitespace-nowrap ${struck}`}>
                      <span className="font-display text-2xl">{formatTime(s.startsAt)}</span>
                      <span className="ml-1.5 text-sm text-ink-soft">to {formatTime(s.endsAt)}</span>
                    </td>
                    <td className={`py-3.5 pr-4 font-medium ${struck}`}>{s.movieTitle}</td>
                    <td className={`hidden py-3.5 pr-4 sm:table-cell ${struck}`}>{euro.format(s.price)}</td>
                    <td className="py-3.5 pr-4 text-sm text-ink-soft">
                      {cancelled ? (
                        'Cancelled'
                      ) : (
                        <div className="flex items-center gap-2.5">
                          <span
                            className="hidden h-1.5 w-24 shrink-0 overflow-hidden sm:block rounded-[1px] bg-paper-2"
                            aria-hidden="true"
                          >
                            <span
                              className="block h-full origin-left animate-[grow_600ms_var(--ease-out)] bg-ink"
                              style={{ width: `${(s.soldSeats / HALL_SEATS) * 100}%` }}
                            />
                          </span>
                          <span className="whitespace-nowrap">
                            {s.soldSeats} sold, {s.heldSeats} held
                          </span>
                        </div>
                      )}
                    </td>
                    <td className="py-3.5 text-right">
                      {!cancelled && (
                        <button
                          type="button"
                          onClick={() => onCancel(s)}
                          disabled={cancel.isPending}
                          aria-label={`Cancel ${s.movieTitle} at ${formatTime(s.startsAt)}`}
                          className="btn-secondary py-1.5"
                        >
                          Cancel
                        </button>
                      )}
                    </td>
                  </tr>
                )
              })}
            </tbody>
          </table>
        </div>
      )}

      <Dialog open={adding} onClose={() => setAdding(false)} title="Add screening">
        {adding && <ScreeningForm defaultDate={date} onDone={() => setAdding(false)} />}
      </Dialog>
    </section>
  )
}
