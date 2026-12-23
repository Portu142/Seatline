import { keepPreviousData, useMutation, useQuery } from '@tanstack/react-query'
import { useState } from 'react'
import { Link } from 'react-router'
import { FilmOccupancyChart } from '../../components/charts/FilmOccupancyChart'
import { RevenueByDayChart } from '../../components/charts/RevenueByDayChart'
import { SeatSalesChart } from '../../components/charts/SeatSalesChart'
import { SlotHeatmap } from '../../components/charts/SlotHeatmap'
import { LoadError } from '../../components/LoadError'
import { locale, t } from '../../i18n'
import {
  downloadSalesCsv,
  formatEuroWhole,
  formatPercent,
  occupancy,
  overviewApi,
  overviewKeys,
  periodRange,
  pointsDelta,
  relativeDelta,
  type Overview,
  type PeriodDays,
} from '../../lib/overview'

const PERIODS: PeriodDays[] = [7, 30, 56]

/** "17 Nov" (or "17 nov") for a yyyy-MM-dd local date. */
function shortDay(date: string): string {
  const [year, month, day] = date.split('-').map(Number)
  return new Date(year, month - 1, day).toLocaleDateString(locale, { day: 'numeric', month: 'short' })
}

/** How many days `from`–`to` spans, both included. */
function spanDays(from: string, to: string): number {
  const utc = (date: string) => {
    const [year, month, day] = date.split('-').map(Number)
    return Date.UTC(year, month - 1, day)
  }
  return Math.round((utc(to) - utc(from)) / 86_400_000) + 1
}

interface DeltaProps {
  /** A fraction for a relative change, percentage points otherwise; `null` when there is no previous period. */
  change: number | null
  unit: 'relative' | 'points'
  /** Whether a rise is good news (revenue) or just a fact (counter share). */
  rising: 'good' | 'neutral'
  days: number
}

/** "▲ 12 % vs previous 30 days": the sign is always a glyph and a word, the colour only repeats it. */
function Delta({ change, unit, rising, days }: DeltaProps) {
  if (change === null) return <dd className="mt-2 text-sm text-ink-soft">{t.overview.noPrevious}</dd>

  const size = unit === 'relative' ? Math.round(Math.abs(change) * 100) : Math.round(Math.abs(change))
  const vs = t.overview.vsPrevious(days)
  if (size === 0) {
    return (
      <dd className="mt-2 text-sm text-ink-soft">
        {t.overview.noChange} {vs}
      </dd>
    )
  }

  const up = change > 0
  // verdict-ok is 3.1:1 on the dark paper, too faint for small text; the pale stub green carries it there.
  const tone = rising === 'neutral' ? 'text-ink' : up ? 'text-verdict-ok dark:text-stub' : 'text-alert'
  const value = unit === 'relative' ? formatPercent(Math.abs(change)) : t.overview.points(size)
  return (
    <dd className="mt-2 text-sm text-ink-soft">
      <span className={`font-semibold whitespace-nowrap tabular-nums ${tone}`}>
        <span aria-hidden="true">{up ? '▲' : '▼'}</span>
        <span className="sr-only">{up ? t.overview.up : t.overview.down}</span> {value}
      </span>{' '}
      {vs}
    </dd>
  )
}

function Figure({ label, value, ...delta }: { label: string; value: string } & DeltaProps) {
  return (
    <div className="min-w-0">
      <dt className="text-sm text-ink-soft">{label}</dt>
      <dd className="mt-1.5 font-display text-4xl sm:text-5xl">{value}</dd>
      <Delta {...delta} />
    </div>
  )
}

function Figures({ data }: { data: Overview }) {
  const { totals: now, previous: before } = data
  const days = spanDays(data.from, data.to)
  const share = now.revenue > 0 ? now.counterRevenue / now.revenue : 0
  const count = new Intl.NumberFormat(locale)
  return (
    <dl className="mt-8 grid grid-cols-2 gap-x-6 gap-y-8 sm:grid-cols-4 sm:gap-x-8">
      <Figure
        label={t.overview.figures.revenue}
        value={formatEuroWhole(now.revenue)}
        change={relativeDelta(now.revenue, before.revenue)}
        unit="relative"
        rising="good"
        days={days}
      />
      <Figure
        label={t.overview.figures.tickets}
        value={count.format(now.tickets)}
        change={relativeDelta(now.tickets, before.tickets)}
        unit="relative"
        rising="good"
        days={days}
      />
      <Figure
        label={t.overview.figures.occupancy}
        value={formatPercent(occupancy(now.tickets, now.capacity))}
        change={pointsDelta(now.tickets, now.capacity, before.tickets, before.capacity)}
        unit="points"
        rising="good"
        days={days}
      />
      <Figure
        label={t.overview.figures.counterShare}
        value={formatPercent(share)}
        change={
          before.capacity > 0
            ? pointsDelta(now.counterRevenue, now.revenue, before.counterRevenue, before.revenue)
            : null
        }
        unit="points"
        rising="neutral"
        days={days}
      />
    </dl>
  )
}

function Skeleton() {
  const block = 'rounded-sm bg-paper-2'
  const frame = (height: string) => (
    <div className="border-t-2 border-rule pt-3">
      <div className={`h-5 w-3/4 ${block}`} />
      <div className={`mt-2 h-4 w-1/2 ${block}`} />
      <div className={`mt-4 ${height} ${block}`} />
    </div>
  )
  return (
    <div role="status" data-skeleton className="mt-8">
      <span className="sr-only">{t.overview.loading}</span>
      <div aria-hidden="true" className="motion-safe:animate-pulse">
        <div className="grid grid-cols-2 gap-x-6 gap-y-8 sm:grid-cols-4 sm:gap-x-8">
          {[0, 1, 2, 3].map((key) => (
            <div key={key}>
              <div className={`h-4 w-20 ${block}`} />
              <div className={`mt-2 h-10 w-28 ${block}`} />
              <div className={`mt-2 h-4 w-36 max-w-full ${block}`} />
            </div>
          ))}
        </div>
        <div className="mt-14 grid gap-14">
          {frame('h-64')}
          <div className="grid gap-14 lg:grid-cols-2">
            {frame('h-48')}
            {frame('h-48')}
          </div>
        </div>
      </div>
    </div>
  )
}

/** Downloads the period's CSV. Keyed by the period, so a failure message does not outlive it. */
function ExportButton({ from, to, disabled }: { from: string; to: string; disabled: boolean }) {
  const run = useMutation({ mutationFn: () => downloadSalesCsv(from, to) })
  return (
    <div className="flex flex-col items-start gap-2 sm:items-end">
      <button type="button" className="btn-secondary" disabled={disabled || run.isPending} onClick={() => run.mutate()}>
        {run.isPending ? t.overview.exporting : t.overview.export}
      </button>
      {run.isError && <LoadError className="text-sm text-alert" message={t.overview.exportFailed} error={run.error} />}
    </div>
  )
}

export function OverviewPage() {
  const [days, setDays] = useState<PeriodDays>(30)
  // Here and not in the map, which leaves the page in a period without screenings.
  const [hallId, setHallId] = useState<string>()
  // Per render, not memoised: a tab left open past midnight moves to the new day's range on its next render.
  const { from, to } = periodRange(days)

  const query = useQuery({
    queryKey: overviewKeys.range(from, to),
    queryFn: () => overviewApi.range(from, to),
    // Switching period keeps the last figures on screen (dimmed) instead of flashing the skeleton.
    placeholderData: keepPreviousData,
  })
  const data = query.isError ? undefined : query.data
  const empty = data !== undefined && data.totals.screenings === 0
  const stale = query.isPlaceholderData

  return (
    <section aria-labelledby="overview-heading">
      <h2 id="overview-heading" className="font-display text-4xl">
        {t.overview.title}
      </h2>

      <div className="mt-4 flex flex-wrap items-start gap-x-6 gap-y-3">
        <div className="flex flex-wrap items-center gap-x-4 gap-y-1">
          <div role="group" aria-label={t.overview.period} className="flex gap-1">
            {PERIODS.map((p) => (
              <button
                key={p}
                type="button"
                aria-pressed={p === days}
                onClick={() => setDays(p)}
                className={`rounded px-3.5 py-2 text-sm font-medium whitespace-nowrap transition-colors duration-200 ${
                  p === days ? 'bg-ink text-paper' : 'text-ink-soft hover:text-ink'
                }`}
              >
                {t.overview.periods[p]}
              </button>
            ))}
          </div>
          <p className="text-sm text-ink-soft tabular-nums">
            {shortDay(from)} – {shortDay(to)} {t.overview.toYesterday}
          </p>
        </div>
        {data && !empty && (
          <div className="sm:ml-auto">
            <ExportButton key={`${from}_${to}`} from={from} to={to} disabled={stale} />
          </div>
        )}
      </div>

      {query.isPending && <Skeleton />}
      {query.isError && (
        <LoadError
          className="mt-8 text-alert"
          message={t.overview.loadError}
          error={query.error}
          onRetry={() => void query.refetch()}
        />
      )}
      {empty && (
        <p className={`mt-8 text-ink-soft transition-opacity ${stale ? 'opacity-50' : ''}`}>
          {t.overview.empty}{' '}
          <Link to="/admin/screenings" className="font-medium text-ink underline underline-offset-4">
            {t.overview.emptyLink}
          </Link>
        </p>
      )}
      {data && !empty && (
        <div aria-busy={stale} className={`transition-opacity duration-200 ${stale ? 'opacity-50' : ''}`}>
          <Figures data={data} />
          <div className="mt-14 grid gap-14">
            <RevenueByDayChart days={data.days} />
            <div className="grid items-start gap-14 lg:grid-cols-2">
              <FilmOccupancyChart movies={data.movies} />
              <SlotHeatmap slots={data.slots} />
            </div>
          </div>
        </div>
      )}
      {/* Outside the figures' box: it loads on its own, so it dims on its own. */}
      {data && !empty && (
        <div className="mt-14">
          <SeatSalesChart from={from} to={to} hallId={hallId} onChooseHall={setHallId} />
        </div>
      )}
    </section>
  )
}
