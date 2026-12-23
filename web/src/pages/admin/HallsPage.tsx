import { useMutation, useQuery, useQueryClient } from '@tanstack/react-query'
import { useState } from 'react'
import { Link } from 'react-router'
import { HallPreview } from '../../components/HallPreview'
import { LoadError } from '../../components/LoadError'
import { t } from '../../i18n'
import { hallName } from '../../lib/hallNames'
import { hallQueryKeys, hallRefusal, hallsApi, invalidateHalls, type AdminHall } from '../../lib/halls'

type Change = 'activate' | 'deactivate' | 'remove'

export function HallsPage() {
  const queryClient = useQueryClient()
  const [actionError, setActionError] = useState<string | null>(null)

  const halls = useQuery({ queryKey: hallQueryKeys.list, queryFn: hallsApi.list })

  const change = useMutation({
    mutationFn: async ({ hall, kind }: { hall: AdminHall; kind: Change }) => {
      await hallsApi[kind](hall.id)
    },
    onSuccess: () => invalidateHalls(queryClient),
    onError: (error) => {
      setActionError(hallRefusal(error))
      // What was on screen is out of date: show the halls as they are now.
      void invalidateHalls(queryClient)
    },
  })

  const run = (hall: AdminHall, kind: Change, question?: string) => {
    if (question && !window.confirm(question)) return
    setActionError(null)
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

  return (
    <section aria-labelledby="halls-heading">
      <div className="flex items-center justify-between">
        <h2 id="halls-heading" className="font-display text-4xl">
          {t.admin.halls}
        </h2>
        <Link to="/admin/halls/new" className="btn-primary">
          {t.halls.add}
        </Link>
      </div>

      {actionError && (
        <p role="alert" className="mt-4 alert">
          {actionError}
        </p>
      )}

      {halls.isPending && (
        <p role="status" className="mt-6 text-ink-soft">
          {t.halls.loading}
        </p>
      )}
      {halls.isError && (
        <LoadError className="mt-6 text-alert" error={halls.error} onRetry={() => void halls.refetch()} />
      )}
      {halls.data && halls.data.length > 0 && (
        <ul className="mt-4 divide-y divide-rule border-y border-rule" aria-label={t.halls.caption}>
          {halls.data.map((hall) => {
            const name = hallName(hall.name)
            return (
              <li key={hall.id} className="flex flex-wrap items-center gap-x-5 gap-y-2 py-4">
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
              </li>
            )
          })}
        </ul>
      )}
    </section>
  )
}
