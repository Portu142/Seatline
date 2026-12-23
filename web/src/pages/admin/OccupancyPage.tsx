import { useQuery, useQueryClient } from '@tanstack/react-query'
import { useCallback, useState } from 'react'
import { Dialog } from '../../components/Dialog'
import { OccupancyMap } from '../../components/OccupancyMap'
import { t } from '../../i18n'
import { LoadError } from '../../components/LoadError'
import { formatDay, formatTime, nextDays } from '../../lib/dates'
import { hallName } from '../../lib/hallNames'
import { barSegments, occupancyApi, occupancyKeys, type Occupancy } from '../../lib/occupancy'
import { useOccupancyUpdates } from '../../lib/useOccupancyUpdates'

function OccupancyBar({ o }: { o: Occupancy }) {
  const seg = barSegments(o)
  return (
    <div
      className="flex h-2.5 w-full min-w-32 overflow-hidden rounded-[1px] bg-paper-2 ring-1 ring-rule"
      aria-hidden="true"
    >
      <span
        className="block h-full origin-left animate-[grow_600ms_var(--ease-out)] bg-verdict-ok transition-[width] duration-500"
        style={{ width: `${seg.inside}%` }}
      />
      <span
        className="block h-full origin-left animate-[grow_600ms_var(--ease-out)] bg-sold transition-[width] duration-500"
        style={{ width: `${seg.soldNotInside}%` }}
      />
    </div>
  )
}

export function OccupancyPage() {
  const queryClient = useQueryClient()
  const [days] = useState(() => nextDays(7))
  const [date, setDate] = useState(days[0])
  const [openId, setOpenId] = useState<string | null>(null)

  const day = useQuery({ queryKey: occupancyKeys.day(date), queryFn: () => occupancyApi.day(date) })
  const map = useQuery({
    queryKey: occupancyKeys.map(openId ?? ''),
    queryFn: () => occupancyApi.map(openId as string),
    enabled: openId !== null,
  })

  const live = (day.data ?? []).filter((o) => o.status === 'Scheduled').map((o) => o.screeningId)
  const onChange = useCallback(
    (screeningId: string) => {
      queryClient.invalidateQueries({ queryKey: occupancyKeys.day(date) })
      queryClient.invalidateQueries({ queryKey: occupancyKeys.map(screeningId) })
    },
    [queryClient, date],
  )
  useOccupancyUpdates(live, onChange)

  const open = day.data?.find((o) => o.screeningId === openId)

  return (
    <section aria-labelledby="occupancy-heading">
      <h2 id="occupancy-heading" className="font-display text-4xl">
        {t.occupancy.title}
      </h2>

      <div role="group" aria-label={t.screenings.chooseDay} className="mt-4 flex gap-2 overflow-x-auto pb-2">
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

      {day.isPending && (
        <p role="status" className="mt-6 text-ink-soft">
          {t.occupancy.loading}
        </p>
      )}
      {day.isError && <LoadError className="mt-6 text-alert" error={day.error} onRetry={() => void day.refetch()} />}
      {day.data && day.data.length === 0 && <p className="mt-6 text-ink-soft">{t.screenings.empty(formatDay(date))}</p>}
      {day.data && day.data.length > 0 && (
        <ul className="mt-4 divide-y divide-rule border-y border-rule">
          {day.data.map((o) => {
            const cancelled = o.status === 'Cancelled'
            const toCome = Math.max(0, o.sold - o.inside)
            return (
              <li key={o.screeningId} className="flex flex-wrap items-center gap-x-6 gap-y-2 py-3.5">
                <div className="w-full shrink-0 [overflow-wrap:anywhere] sm:w-48">
                  <span className={`font-display text-2xl ${cancelled ? 'text-ink-soft line-through' : ''}`}>
                    {formatTime(o.startsAt)}
                  </span>{' '}
                  <span className="ml-1 text-sm text-ink-soft">{hallName(o.hallName)}</span>{' '}
                  <span className={`ml-1 font-medium ${cancelled ? 'text-ink-soft line-through' : ''}`}>
                    {o.movieTitle}
                  </span>
                </div>
                {cancelled ? (
                  <span className="text-sm text-ink-soft">{t.screenings.cancelled}</span>
                ) : (
                  <>
                    <div className="flex min-w-48 flex-1 flex-col gap-1.5">
                      <OccupancyBar o={o} />
                      <p className="text-sm text-ink-soft tabular-nums">
                        <strong className="font-semibold text-ink">{t.occupancy.insideCount(o.inside)}</strong>
                        {' · '}
                        {t.occupancy.toComeCount(toCome)}
                        {' · '}
                        {t.occupancy.freeCount(Math.max(0, o.capacity - o.sold))}
                        {o.held > 0 && ` (${t.occupancy.heldCount(o.held)})`}
                      </p>
                    </div>
                    <button
                      type="button"
                      onClick={() => setOpenId(o.screeningId)}
                      aria-label={t.occupancy.openMap(o.movieTitle, formatTime(o.startsAt), hallName(o.hallName))}
                      className="btn-secondary py-1.5"
                    >
                      {t.occupancy.map}
                    </button>
                  </>
                )}
              </li>
            )
          })}
        </ul>
      )}

      <Dialog
        open={openId !== null}
        onClose={() => setOpenId(null)}
        title={
          open ? `${formatTime(open.startsAt)} · ${open.movieTitle} · ${hallName(open.hallName)}` : t.occupancy.title
        }
        size="wide"
      >
        {map.isPending && (
          <p role="status" className="text-ink-soft">
            {t.occupancy.loadingMap}
          </p>
        )}
        {map.isError && <LoadError className="text-alert" error={map.error} onRetry={() => void map.refetch()} />}
        {map.data && <OccupancyMap map={map.data} />}
      </Dialog>
    </section>
  )
}
