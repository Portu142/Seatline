import { keepPreviousData, useInfiniteQuery } from '@tanstack/react-query'
import { useState } from 'react'
import { Link } from 'react-router'
import { LoadError } from '../../components/LoadError'
import { t } from '../../i18n'
import {
  ACTIVITY_CATEGORIES,
  activityApi,
  activityKeys,
  activityRange,
  describeChange,
  describeEntry,
  entryChanges,
  formatActivityTime,
  hasOrderCode,
  type ActivityCategory,
  type ActivityEntry,
  type ActivityParams,
} from '../../lib/activity'

const control = 'mt-1 w-full rounded-md border border-rule bg-paper px-3 py-2'

/** The sentence, with the order code (when the entry has one) as a link to the Orders tab searched by it. */
function Sentence({ entry }: { entry: ActivityEntry }) {
  const sentence = describeEntry(entry, t)
  const at = hasOrderCode(entry) ? sentence.indexOf(entry.subjectLabel) : -1
  if (at < 0) return <>{sentence}</>
  const code = entry.subjectLabel
  return (
    <>
      {sentence.slice(0, at)}
      <Link
        to={`/admin/orders?code=${encodeURIComponent(code)}`}
        className="font-medium text-ink underline underline-offset-4"
      >
        {code}
      </Link>
      {sentence.slice(at + code.length)}
    </>
  )
}

function Row({ entry }: { entry: ActivityEntry }) {
  const [open, setOpen] = useState(false)
  const changes = entry.action.endsWith('.updated') ? entryChanges(entry) : []
  return (
    <li data-entry className="py-3 sm:grid sm:grid-cols-[9.5rem_1fr] sm:gap-x-4">
      <time dateTime={entry.at} className="block text-sm text-ink-soft tabular-nums">
        {formatActivityTime(entry.at)}
      </time>
      <div className="mt-0.5 min-w-0 sm:mt-0">
        <p className="text-ink">
          <Sentence entry={entry} />
        </p>
        {changes.length > 0 && (
          <>
            <button
              type="button"
              aria-expanded={open}
              onClick={() => setOpen((value) => !value)}
              className="mt-1 text-sm font-medium text-ink-soft underline underline-offset-4 hover:text-ink"
            >
              {open ? t.activity.hideChanges : t.activity.showChanges}
            </button>
            {open && (
              <ul className="mt-2 space-y-1 border-l-2 border-rule pl-3 text-sm text-ink-soft">
                {changes.map((change) => (
                  <li key={change.field}>{describeChange(change, t, entry.action)}</li>
                ))}
              </ul>
            )}
          </>
        )}
      </div>
    </li>
  )
}

function Skeleton() {
  return (
    <div role="status" data-skeleton className="mt-6">
      <span className="sr-only">{t.activity.loading}</span>
      <div aria-hidden="true" className="divide-y divide-rule border-y border-rule motion-safe:animate-pulse">
        {[0, 1, 2, 3, 4, 5].map((key) => (
          <div key={key} className="py-3">
            <div className="h-4 w-28 rounded-sm bg-paper-2" />
            <div className="mt-2 h-4 w-3/4 rounded-sm bg-paper-2" />
          </div>
        ))}
      </div>
    </div>
  )
}

/** Who did what, and when: the append-only log of staff actions, as sentences. */
export function ActivityPage() {
  // Per render, like the Overview: a tab left open past midnight keeps its range until the filters are cleared.
  const [initial] = useState(() => activityRange(30))
  const [from, setFrom] = useState(initial.from)
  const [to, setTo] = useState(initial.to)
  const [actor, setActor] = useState('')
  const [category, setCategory] = useState<ActivityCategory | ''>('')
  const [filtersOpen, setFiltersOpen] = useState(false)

  const validRange = from !== '' && to !== '' && from <= to
  const filtered = actor !== '' || category !== '' || from !== initial.from || to !== initial.to
  const base: Omit<ActivityParams, 'before'> = {
    from,
    to,
    ...(actor && { actor }),
    ...(category && { category }),
  }

  const query = useInfiniteQuery({
    queryKey: activityKeys.list(base),
    queryFn: ({ pageParam }) => activityApi.list({ ...base, ...(pageParam && { before: pageParam }) }),
    initialPageParam: '',
    getNextPageParam: (last) => last.next ?? undefined,
    enabled: validRange,
    // Changing a filter keeps the rows (dimmed) and the person list instead of flashing the skeleton.
    placeholderData: keepPreviousData,
  })

  const entries = query.data?.pages.flatMap((page) => page.entries) ?? []
  const actors = query.data?.pages[0]?.actors ?? []
  const stale = query.isPlaceholderData

  const clearFilters = () => {
    setFrom(initial.from)
    setTo(initial.to)
    setActor('')
    setCategory('')
  }

  return (
    <section aria-labelledby="activity-heading">
      <h2 id="activity-heading" className="font-display text-4xl">
        {t.activity.title}
      </h2>

      <button
        type="button"
        aria-expanded={filtersOpen}
        aria-controls="activity-filters"
        onClick={() => setFiltersOpen((open) => !open)}
        className="btn-secondary mt-4 sm:hidden"
      >
        {t.activity.filters}
      </button>
      <div
        id="activity-filters"
        className={`${filtersOpen ? 'grid' : 'hidden'} mt-3 grid-cols-2 gap-3 sm:mt-4 sm:flex sm:flex-wrap sm:items-end`}
      >
        <div className="col-span-2 sm:col-span-1">
          <label htmlFor="activity-person" className="block text-sm font-medium">
            {t.activity.person}
          </label>
          <select
            id="activity-person"
            value={actor}
            onChange={(event) => setActor(event.target.value)}
            className={control}
          >
            <option value="">{t.activity.everyone}</option>
            {actors.map((person) => (
              <option key={person.id ?? 'system'} value={person.id ?? 'system'}>
                {person.id === null ? t.activity.system : person.name}
              </option>
            ))}
          </select>
        </div>
        <div className="col-span-2 sm:col-span-1">
          <label htmlFor="activity-kind" className="block text-sm font-medium">
            {t.activity.kind}
          </label>
          <select
            id="activity-kind"
            value={category}
            onChange={(event) => setCategory(event.target.value as ActivityCategory | '')}
            className={control}
          >
            <option value="">{t.activity.allKinds}</option>
            {ACTIVITY_CATEGORIES.map((kind) => (
              <option key={kind} value={kind}>
                {t.activity.kinds[kind]}
              </option>
            ))}
          </select>
        </div>
        <div>
          <label htmlFor="activity-from" className="block text-sm font-medium">
            {t.activity.from}
          </label>
          <input
            id="activity-from"
            type="date"
            value={from}
            onChange={(e) => setFrom(e.target.value)}
            className={control}
          />
        </div>
        <div>
          <label htmlFor="activity-to" className="block text-sm font-medium">
            {t.activity.to}
          </label>
          <input id="activity-to" type="date" value={to} onChange={(e) => setTo(e.target.value)} className={control} />
        </div>
      </div>

      {!validRange && (
        <p role="alert" className="mt-4 text-alert">
          {t.activity.badRange}
        </p>
      )}
      {validRange && query.isPending && <Skeleton />}
      {validRange && query.isError && !query.data && (
        <LoadError
          className="mt-6 text-alert"
          message={t.activity.loadError}
          error={query.error}
          onRetry={() => void query.refetch()}
        />
      )}
      {validRange && query.data && entries.length === 0 && (
        <div className="mt-6 text-ink-soft">
          <p>{filtered ? t.activity.noResults : t.activity.empty}</p>
          {filtered && (
            <button type="button" onClick={clearFilters} className="btn-secondary mt-3">
              {t.activity.clearFilters}
            </button>
          )}
        </div>
      )}
      {validRange && entries.length > 0 && (
        <div aria-busy={stale} className={`transition-opacity duration-200 ${stale ? 'opacity-50' : ''}`}>
          <ul aria-label={t.activity.list} className="mt-6 divide-y divide-rule border-y border-rule">
            {entries.map((entry) => (
              <Row key={entry.id} entry={entry} />
            ))}
          </ul>
          {query.isFetchNextPageError && (
            <LoadError className="mt-4 text-alert" message={t.activity.loadError} error={query.error} />
          )}
          {query.hasNextPage && (
            <button
              type="button"
              onClick={() => void query.fetchNextPage()}
              disabled={query.isFetchingNextPage}
              className="btn-secondary mt-6"
            >
              {query.isFetchingNextPage ? t.activity.loadingMore : t.activity.loadMore}
            </button>
          )}
        </div>
      )}
    </section>
  )
}
