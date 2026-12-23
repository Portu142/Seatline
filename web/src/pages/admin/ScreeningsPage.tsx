import { useMutation, useQuery, useQueryClient } from '@tanstack/react-query'
import { useState } from 'react'
import { Dialog } from '../../components/Dialog'
import { locale, t } from '../../i18n'
import { LoadError } from '../../components/LoadError'
import { ApiError } from '../../lib/api'
import { catalogApi, queryKeys, type AdminScreening, type CounterRefunds } from '../../lib/catalog'
import { clientErrorMessage } from '../../lib/errors'
import { cinemaDays, formatCinemaTime, formatDay } from '../../lib/dates'
import { hallName } from '../../lib/hallNames'
import { ScreeningForm } from './ScreeningForm'

const euro = new Intl.NumberFormat(locale, { style: 'currency', currency: 'EUR' })

export function ScreeningsPage() {
  const queryClient = useQueryClient()
  const [days] = useState(() => cinemaDays(7))
  const [date, setDate] = useState(days[0])
  const [adding, setAdding] = useState(false)
  const [editingId, setEditingId] = useState<string | null>(null)
  const [saved, setSaved] = useState<string | null>(null)
  const [cancelError, setCancelError] = useState<string | null>(null)
  const [counterRefunds, setCounterRefunds] = useState<CounterRefunds | null>(null)

  const screenings = useQuery({
    queryKey: queryKeys.adminScreenings(date),
    queryFn: () => catalogApi.adminScreenings(date),
  })

  /** Read from the list so that a refresh after a refused save updates what the form knows. */
  const editing = screenings.data?.find((s) => s.id === editingId) ?? null

  const cancel = useMutation({
    mutationFn: (id: string) => catalogApi.cancelScreening(id),
    onSuccess: (cancelled) => {
      setCounterRefunds(cancelled.counterRefunds.purchases > 0 ? cancelled.counterRefunds : null)
      return queryClient.invalidateQueries({ queryKey: queryKeys.adminScreenings(date) })
    },
    onError: (error) =>
      setCancelError(error instanceof ApiError ? clientErrorMessage(error) : t.screenings.cancelFailed),
  })

  const onCancel = (screening: AdminScreening) => {
    const time = formatCinemaTime(screening.startsAt)
    const hall = hallName(screening.hallName)
    const question =
      screening.paidOrders > 0
        ? t.screenings.confirmCancelWithSales(
            screening.movieTitle,
            time,
            hall,
            screening.paidOrders,
            screening.soldSeats,
          )
        : t.screenings.confirmCancel(screening.movieTitle, time, hall)
    if (!window.confirm(question)) return
    setCancelError(null)
    setCounterRefunds(null)
    setSaved(null)
    cancel.mutate(screening.id)
  }

  const selectDay = (day: string) => {
    setDate(day)
    setCancelError(null)
    setCounterRefunds(null)
    setSaved(null)
  }

  const cancelButton = (s: AdminScreening) => {
    const hasStarted = new Date(s.startsAt).getTime() <= screenings.dataUpdatedAt
    return (
      <div className="flex flex-col items-end gap-1">
        <div className="flex gap-2">
          {!hasStarted && (
            <button
              type="button"
              onClick={() => {
                setSaved(null)
                setEditingId(s.id)
              }}
              aria-label={t.screenings.editLabel(s.movieTitle, formatCinemaTime(s.startsAt), hallName(s.hallName))}
              className="btn-secondary py-1.5"
            >
              {t.screenings.edit}
            </button>
          )}
          <button
            type="button"
            onClick={() => onCancel(s)}
            disabled={cancel.isPending || hasStarted}
            aria-label={t.screenings.cancelLabel(s.movieTitle, formatCinemaTime(s.startsAt), hallName(s.hallName))}
            className="btn-secondary py-1.5"
          >
            {t.admin.cancel}
          </button>
        </div>
        {hasStarted && <span className="text-xs text-ink-soft">{t.screenings.alreadyStarted}</span>}
      </div>
    )
  }

  return (
    <section aria-labelledby="screenings-heading">
      <div className="flex items-center justify-between">
        <h2 id="screenings-heading" className="font-display text-4xl">
          {t.admin.screenings}
        </h2>
        <button
          type="button"
          onClick={() => {
            setSaved(null)
            setAdding(true)
          }}
          className="btn-primary"
        >
          {t.screenings.add}
        </button>
      </div>

      <div role="group" aria-label={t.screenings.chooseDay} className="mt-4 flex gap-2 overflow-x-auto pb-2">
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

      {saved && (
        <p role="status" className="mt-4 alert">
          {saved}
        </p>
      )}

      {counterRefunds && (
        <p role="status" className="mt-4 alert">
          {t.screenings.counterRefunds(
            euro.format(counterRefunds.cash),
            euro.format(counterRefunds.card),
            counterRefunds.purchases,
          )}
        </p>
      )}

      {screenings.isPending && (
        <p role="status" className="mt-6 text-ink-soft">
          {t.screenings.loading}
        </p>
      )}
      {screenings.isError && (
        <LoadError className="mt-6 text-alert" error={screenings.error} onRetry={() => void screenings.refetch()} />
      )}
      {screenings.data && screenings.data.length === 0 && (
        <p className="mt-6 text-ink-soft">{t.screenings.empty(formatDay(date))}</p>
      )}
      {screenings.data && screenings.data.length > 0 && (
        <>
          <ul
            className="mt-4 divide-y divide-rule border-y border-rule lg:hidden"
            aria-label={t.screenings.caption(formatDay(date))}
          >
            {screenings.data.map((s) => {
              const cancelled = s.status === 'Cancelled'
              const struck = cancelled ? 'text-ink-soft line-through decoration-1' : ''
              return (
                <li key={s.id} className="flex items-center gap-x-4 py-3.5">
                  <div className="min-w-0 flex-1">
                    <p className={struck}>
                      <span className="font-display text-2xl">{formatCinemaTime(s.startsAt)}</span>
                      <span className="ml-1.5 text-sm text-ink-soft">
                        {t.screenings.until(formatCinemaTime(s.endsAt))}
                      </span>
                    </p>
                    <p className={`font-medium ${struck}`}>{s.movieTitle}</p>
                    <p className="text-sm text-ink-soft tabular-nums [overflow-wrap:anywhere]">
                      <span className={struck}>{hallName(s.hallName)}</span>
                      {' · '}
                      <span className={struck}>{euro.format(s.price)}</span>
                      {' · '}
                      {cancelled ? t.screenings.cancelled : t.screenings.soldHeld(s.soldSeats, s.heldSeats)}
                    </p>
                  </div>
                  {!cancelled && <div className="shrink-0">{cancelButton(s)}</div>}
                </li>
              )
            })}
          </ul>
          <table className="mt-4 hidden w-full text-left lg:table">
            <caption className="sr-only">{t.screenings.caption(formatDay(date))}</caption>
            <thead className="text-sm text-ink-soft">
              <tr className="border-b border-rule">
                <th scope="col" className="py-2 pr-4 font-medium">
                  {t.screenings.time}
                </th>
                <th scope="col" className="py-2 pr-4 font-medium">
                  {t.halls.label}
                </th>
                <th scope="col" className="py-2 pr-4 font-medium">
                  {t.screenings.movie}
                </th>
                <th scope="col" className="hidden py-2 pr-4 font-medium sm:table-cell">
                  {t.screenings.price}
                </th>
                <th scope="col" className="py-2 pr-4 font-medium">
                  {t.screenings.seats}
                </th>
                <th scope="col" className="py-2 font-medium">
                  <span className="sr-only">{t.admin.actions}</span>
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
                      <span className="font-display text-2xl">{formatCinemaTime(s.startsAt)}</span>
                      <span className="ml-1.5 text-sm text-ink-soft">
                        {t.screenings.until(formatCinemaTime(s.endsAt))}
                      </span>
                    </td>
                    <td className={`py-3.5 pr-4 text-sm ${struck}`}>
                      <span className="block min-w-20 [overflow-wrap:anywhere]">{hallName(s.hallName)}</span>
                    </td>
                    <td className={`py-3.5 pr-4 font-medium ${struck}`}>{s.movieTitle}</td>
                    <td className={`hidden py-3.5 pr-4 sm:table-cell ${struck}`}>{euro.format(s.price)}</td>
                    <td className="py-3.5 pr-4 text-sm text-ink-soft">
                      {cancelled ? (
                        t.screenings.cancelled
                      ) : (
                        <div className="flex items-center gap-2.5">
                          <span
                            className="hidden h-1.5 w-24 shrink-0 overflow-hidden sm:block rounded-[1px] bg-paper-2"
                            aria-hidden="true"
                          >
                            <span
                              className="block h-full origin-left animate-[grow_600ms_var(--ease-out)] bg-ink"
                              style={{ width: `${(s.soldSeats / s.capacity) * 100}%` }}
                            />
                          </span>
                          <span className="whitespace-nowrap">{t.screenings.soldHeld(s.soldSeats, s.heldSeats)}</span>
                        </div>
                      )}
                    </td>
                    <td className="py-3.5 text-right">{!cancelled && cancelButton(s)}</td>
                  </tr>
                )
              })}
            </tbody>
          </table>
        </>
      )}

      <Dialog open={editing !== null} onClose={() => setEditingId(null)} title={t.screeningForm.editTitle}>
        {editing && (
          <ScreeningForm
            key={editing.id}
            defaultDate={date}
            screening={editing}
            onDone={(status) => {
              setEditingId(null)
              if (status) setSaved(status)
            }}
          />
        )}
      </Dialog>

      <Dialog open={adding} onClose={() => setAdding(false)} title={t.screenings.add}>
        {adding && (
          <ScreeningForm
            defaultDate={date}
            onDone={() => {
              setSaved(null)
              setAdding(false)
            }}
          />
        )}
      </Dialog>
    </section>
  )
}
