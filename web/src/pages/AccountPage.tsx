import { useQuery } from '@tanstack/react-query'
import { useMemo, useState } from 'react'
import { Link } from 'react-router'
import { t } from '../i18n'
import { ListSkeleton } from '../components/ListSkeleton'
import { LoadError } from '../components/LoadError'
import { authApi } from '../lib/api'
import { queryKeys } from '../lib/catalog'
import { formatDay, formatTime, localDate } from '../lib/dates'
import { hallName } from '../lib/hallNames'
import { groupByScreening, ticketsApi } from '../lib/tickets'

export function AccountPage() {
  const me = useQuery({ queryKey: ['me'], queryFn: authApi.me })
  const tickets = useQuery({ queryKey: queryKeys.tickets, queryFn: ticketsApi.list })
  const [now] = useState(() => Date.now())
  const upcoming = useMemo(
    () => (tickets.data ? groupByScreening(tickets.data, now).upcoming : null),
    [tickets.data, now],
  )
  const next = upcoming?.[0]
  const upcomingTickets =
    upcoming?.reduce((sum, g) => sum + g.tickets.filter((x) => x.status === 'Valid').length, 0) ?? 0
  const roles = me.data?.roles ?? []
  const isAdmin = roles.includes('admin')
  const isStaff = isAdmin || roles.includes('validator')

  return (
    <div className="max-w-2xl py-12">
      <h1 className="font-display text-6xl">{t.account.title}</h1>

      {me.isPending && <ListSkeleton label={t.account.loading} rows={3} className="mt-8" />}
      {me.isError && (
        <LoadError
          className="mt-6 text-alert"
          message={t.account.loadError}
          error={me.error}
          onRetry={() => void me.refetch()}
        />
      )}

      {me.data && (
        <dl className="mt-8 divide-y divide-rule border-y border-rule">
          <div className="flex justify-between gap-4 py-4">
            <dt className="text-ink-soft">{t.account.name}</dt>
            <dd className="font-medium text-ink">{me.data.displayName}</dd>
          </div>
          <div className="flex justify-between gap-4 py-4">
            <dt className="text-ink-soft">{t.account.email}</dt>
            <dd className="font-medium text-ink">{me.data.email}</dd>
          </div>
          <div className="flex justify-between gap-4 py-4">
            <dt className="text-ink-soft">{t.account.role}</dt>
            <dd className="flex flex-wrap justify-end gap-2">
              {me.data.roles.map((role) => (
                <span key={role} className="rounded-sm bg-stub px-2.5 py-1 text-xs font-semibold text-[#1c2754]">
                  {t.roles[role] ?? role}
                </span>
              ))}
            </dd>
          </div>
        </dl>
      )}

      {tickets.isError && (
        <LoadError
          className="mt-8 text-alert"
          message={t.account.ticketsLoadError}
          error={tickets.error}
          onRetry={() => void tickets.refetch()}
        />
      )}

      {upcoming && (
        <section className="mt-10" aria-labelledby="next-heading">
          <h2 id="next-heading" className="text-sm font-semibold text-ink-soft">
            {t.account.nextScreening}
          </h2>
          {next ? (
            <div className="mt-3 border-l-4 border-ticket bg-paper-2 px-4 py-4">
              <Link to="/tickets" className="font-display text-3xl hover:underline">
                {next.screening.movieTitle}
              </Link>
              <p className="mt-1 text-sm text-ink-soft">
                {formatDay(localDate(next.screening.startsAt))} · {formatTime(next.screening.startsAt)} ·{' '}
                {hallName(next.screening.hallName)}
              </p>
              <p className="mt-3 text-sm text-ink">{t.account.upcomingCount(upcomingTickets)}</p>
            </div>
          ) : (
            <p className="mt-3 text-ink-soft">{t.account.noUpcoming}</p>
          )}
        </section>
      )}

      <p className="mt-8">
        <Link to="/tickets" className="btn-primary inline-block">
          {t.account.ticketsLink}
        </Link>
      </p>

      {isStaff && (
        <section className="mt-10" aria-labelledby="staff-heading">
          <h2 id="staff-heading" className="text-sm font-semibold text-ink-soft">
            {t.account.staff}
          </h2>
          <div className="mt-3 flex flex-wrap gap-3">
            {isAdmin && (
              <Link to="/admin" className="btn-secondary inline-block">
                {t.layout.boxOffice}
              </Link>
            )}
            <Link to="/door" className="btn-secondary inline-block">
              {t.layout.door}
            </Link>
          </div>
        </section>
      )}
    </div>
  )
}
