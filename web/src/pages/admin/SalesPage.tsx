import { useQuery, useQueryClient } from '@tanstack/react-query'
import { useCallback, useState } from 'react'
import { ListSkeleton } from '../../components/ListSkeleton'
import { LoadError } from '../../components/LoadError'
import { t } from '../../i18n'
import { formatDay, formatTime, nextDays } from '../../lib/dates'
import { hallName } from '../../lib/hallNames'
import { formatPercent } from '../../lib/overview'
import { averageOccupancy, formatEuro, salesApi, salesKeys, type ScreeningSales } from '../../lib/sales'
import { useKeepInSight } from '../../lib/useKeepInSight'
import { useOccupancyUpdates } from '../../lib/useOccupancyUpdates'

/** The seven days before today, today and the seven days after, as yyyy-MM-dd. */
function salesDays(): string[] {
  const today = new Date()
  return nextDays(15, new Date(today.getFullYear(), today.getMonth(), today.getDate() - 7))
}

function SalesBar({ ratio }: { ratio: number }) {
  return (
    <div
      className="flex h-2.5 w-full min-w-32 overflow-hidden rounded-[1px] bg-paper-2 ring-1 ring-rule"
      aria-hidden="true"
    >
      <span
        className="block h-full origin-left animate-[grow_600ms_var(--ease-out)] bg-sold transition-[width] duration-500"
        style={{ width: `${ratio * 100}%` }}
      />
    </div>
  )
}

function Total({ label, value }: { label: string; value: string }) {
  return (
    <div>
      <dt className="text-sm text-ink-soft">{label}</dt>
      <dd className="font-display text-4xl tabular-nums">{value}</dd>
    </div>
  )
}

function ScreeningRow({ s }: { s: ScreeningSales }) {
  const ratio = averageOccupancy(s)
  return (
    <li className="flex flex-wrap items-center gap-x-6 gap-y-2 py-3.5">
      <div className="w-full shrink-0 [overflow-wrap:anywhere] sm:w-48">
        <span className="font-display text-2xl">{formatTime(s.startsAt)}</span>{' '}
        <span className="ml-1 text-sm text-ink-soft">{hallName(s.hallName)}</span>{' '}
        <span className="ml-1 font-medium">{s.movieTitle}</span>
      </div>
      <div className="flex min-w-48 flex-1 flex-col gap-1.5">
        <SalesBar ratio={ratio} />
        <p className="text-sm text-ink-soft tabular-nums">
          <strong className="font-semibold text-ink">{t.sales.ticketsOf(s.ticketsSold, s.capacity)}</strong>
          {' · '}
          {formatPercent(ratio)}
        </p>
        <p className="text-sm text-ink-soft tabular-nums">
          {t.sales.channelSplit(s.ticketsSold - s.counterTicketsSold, s.counterTicketsSold)}
        </p>
      </div>
      <div className="sm:w-28 sm:text-right">
        <p className="font-display text-2xl tabular-nums">{formatEuro(s.revenue)}</p>
        <p className="text-sm text-ink-soft tabular-nums">{t.sales.counterRevenue(formatEuro(s.counterRevenue))}</p>
      </div>
    </li>
  )
}

export function SalesPage() {
  const queryClient = useQueryClient()
  const [days] = useState(salesDays)
  const [date, setDate] = useState(() => days[7])
  const strip = useKeepInSight<HTMLDivElement>('[aria-pressed="true"]', date)

  const day = useQuery({ queryKey: salesKeys.day(date), queryFn: () => salesApi.day(date) })

  const live = (day.data?.screenings ?? []).map((s) => s.screeningId)
  const onChange = useCallback(() => {
    queryClient.invalidateQueries({ queryKey: salesKeys.day(date) })
  }, [queryClient, date])
  useOccupancyUpdates(live, onChange)

  return (
    <section aria-labelledby="sales-heading">
      <h2 id="sales-heading" className="font-display text-4xl">
        {t.sales.title}
      </h2>

      <div
        ref={strip}
        role="group"
        aria-label={t.screenings.chooseDay}
        className="mt-4 flex gap-2 overflow-x-auto pb-2"
      >
        {days.map((d) => (
          <button
            key={d}
            type="button"
            aria-pressed={d === date}
            onClick={() => setDate(d)}
            className={`rounded px-3.5 py-2 text-sm font-medium whitespace-nowrap transition-colors duration-200 ${
              d === date ? 'bg-ink text-paper' : 'text-ink-soft hover:text-ink'
            }`}
          >
            {formatDay(d)}
          </button>
        ))}
      </div>

      {day.isPending && <ListSkeleton label={t.sales.loading} />}
      {day.isError && <LoadError className="mt-6 text-alert" error={day.error} onRetry={() => void day.refetch()} />}
      {day.data && day.data.screenings.length === 0 && (
        <p className="mt-6 text-ink-soft">{t.sales.empty(formatDay(date))}</p>
      )}
      {day.data && day.data.screenings.length > 0 && (
        <>
          <dl className="mt-6 grid gap-x-10 gap-y-4 sm:grid-cols-3">
            <Total label={t.sales.tickets} value={String(day.data.ticketsSold)} />
            <Total label={t.sales.revenue} value={formatEuro(day.data.revenue)} />
            <Total label={t.sales.averageOccupancy} value={formatPercent(averageOccupancy(day.data))} />
          </dl>
          <p className="mt-3 text-sm text-ink-soft tabular-nums">
            {t.sales.channelSplit(day.data.ticketsSold - day.data.counterTicketsSold, day.data.counterTicketsSold)}
            {' · '}
            {t.sales.counterRevenue(formatEuro(day.data.counterRevenue))}
          </p>
          <ul className="mt-6 divide-y divide-rule border-y border-rule">
            {day.data.screenings.map((s) => (
              <ScreeningRow key={s.screeningId} s={s} />
            ))}
          </ul>
        </>
      )}
    </section>
  )
}
