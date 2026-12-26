import { useMutation, useQuery, useQueryClient } from '@tanstack/react-query'
import { useEffect, useRef, useState } from 'react'
import { Link } from 'react-router'
import { HallPreview } from '../../components/HallPreview'
import { ListSkeleton } from '../../components/ListSkeleton'
import { LoadError } from '../../components/LoadError'
import { t } from '../../i18n'
import { hallName } from '../../lib/hallNames'
import { hallQueryKeys, hallRefusal, hallsApi, invalidateHalls, type AdminHall } from '../../lib/halls'

type Change = 'activate' | 'deactivate' | 'remove'

export function HallsPage() {
  const queryClient = useQueryClient()
  const [refusal, setRefusal] = useState<{ hallId: string; text: string } | null>(null)
  const heading = useRef<HTMLHeadingElement>(null)
  const list = useRef<HTMLUListElement>(null)
  const lastChange = useRef<{ hallId: string; kind: Change } | null>(null)

  const halls = useQuery({ queryKey: hallQueryKeys.list, queryFn: hallsApi.list })

  const change = useMutation({
    mutationFn: async ({ hall, kind }: { hall: AdminHall; kind: Change }) => {
      await hallsApi[kind](hall.id)
    },
    onSuccess: () => invalidateHalls(queryClient),
    onError: (error, { hall }) => {
      setRefusal({ hallId: hall.id, text: t.halls.refused(hallName(hall.name), hallRefusal(error)) })
      // What was on screen is out of date: show the halls as they are now.
      return invalidateHalls(queryClient)
    },
  })

  // The browser drops the focus from a button that is disabled during a change or goes away with it.
  useEffect(() => {
    if (change.isPending || !lastChange.current) return
    const { hallId, kind } = lastChange.current
    lastChange.current = null
    if (document.activeElement && document.activeElement !== document.body) return
    const card = [...(list.current?.children ?? [])].find((item) => item.getAttribute('data-hall') === hallId)
    const button =
      card?.querySelector<HTMLElement>(`[data-change="${kind === 'remove' ? 'remove' : 'active'}"]`) ??
      card?.querySelector<HTMLElement>('[data-change="active"]')
    ;(button ?? heading.current)?.focus()
  }, [change.isPending])

  const run = (hall: AdminHall, kind: Change, question?: string) => {
    if (question && !window.confirm(question)) return
    setRefusal(null)
    lastChange.current = { hallId: hall.id, kind }
    change.mutate({ hall, kind })
  }

  const actionClass = 'rounded-md px-2 py-1 text-sm font-medium hover:text-ink'
  const actions = (hall: AdminHall, name: string) => (
    <>
      <Link to={`/admin/halls/${hall.id}`} aria-label={t.halls.editLabel(name)} className={`${actionClass} text-ink`}>
        {t.halls.editAction}
      </Link>
      <Link
        to={`/admin/halls/new?from=${hall.id}`}
        aria-label={t.halls.duplicateLabel(name)}
        className={`${actionClass} text-ink`}
      >
        {t.halls.duplicateAction}
      </Link>
      <button
        type="button"
        data-change="active"
        onClick={() => (hall.active ? run(hall, 'deactivate', t.halls.confirmDeactivate(name)) : run(hall, 'activate'))}
        disabled={change.isPending}
        aria-label={hall.active ? t.halls.deactivateLabel(name) : t.halls.activateLabel(name)}
        className={`${actionClass} ${hall.active ? 'text-alert' : 'text-ink'} disabled:opacity-60`}
      >
        {hall.active ? t.halls.deactivateAction : t.halls.activateAction}
      </button>
      {!hall.planLocked && (
        <button
          type="button"
          data-change="remove"
          onClick={() => run(hall, 'remove', t.halls.confirmDelete(name))}
          disabled={change.isPending}
          aria-label={t.halls.deleteLabel(name)}
          className={`${actionClass} text-alert disabled:opacity-60`}
        >
          {t.halls.deleteAction}
        </button>
      )}
    </>
  )

  const refusalText = refusal && (
    <p role="alert" className="alert w-full">
      {refusal.text}
    </p>
  )
  const refusedCard = halls.data?.some((hall) => hall.id === refusal?.hallId)

  return (
    <section aria-labelledby="halls-heading">
      <div className="flex items-center justify-between">
        <h2 ref={heading} id="halls-heading" tabIndex={-1} className="font-display text-4xl">
          {t.admin.halls}
        </h2>
        <Link to="/admin/halls/new" className="btn-primary">
          {t.halls.add}
        </Link>
      </div>

      {refusalText && !refusedCard && <div className="mt-4">{refusalText}</div>}

      {halls.isPending && <ListSkeleton label={t.halls.loading} />}
      {halls.isError && (
        <LoadError className="mt-6 text-alert" error={halls.error} onRetry={() => void halls.refetch()} />
      )}
      {halls.data?.length === 0 && <p className="mt-6 text-ink-soft">{t.halls.empty}</p>}
      {halls.data && halls.data.length > 0 && (
        <ul ref={list} className="mt-4 divide-y divide-rule border-y border-rule" aria-label={t.halls.caption}>
          {halls.data.map((hall) => {
            const name = hallName(hall.name)
            return (
              <li key={hall.id} data-hall={hall.id} className="flex flex-wrap items-center gap-x-5 gap-y-2 py-4">
                <HallPreview plan={hall.plan} label={t.halls.planLabel(name)} />
                <div className="min-w-0 flex-1">
                  <p className="font-medium text-ink [overflow-wrap:anywhere]">{name}</p>
                  <p className="text-sm text-ink-soft">
                    {t.screening.seatCount(hall.capacity)}
                    {' · '}
                    {hall.active ? t.halls.active : t.halls.inactive}
                  </p>
                  <p className="text-sm text-ink-soft">{t.halls.upcoming(hall.upcomingScreenings)}</p>
                </div>
                <div className="-ml-2 flex w-full flex-wrap md:ml-0 md:w-auto">{actions(hall, name)}</div>
                {refusal?.hallId === hall.id && refusalText}
              </li>
            )
          })}
        </ul>
      )}
    </section>
  )
}
