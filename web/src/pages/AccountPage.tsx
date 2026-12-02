import { useQuery } from '@tanstack/react-query'
import { Link } from 'react-router'
import { t } from '../i18n'
import { authApi, apiFetch, type AreaResponse } from '../lib/api'
import { useAuth } from '../auth/useAuth'

export function AccountPage() {
  const { hasRole } = useAuth()
  const me = useQuery({ queryKey: ['me'], queryFn: authApi.me })
  const door = useQuery({
    queryKey: ['door-status'],
    queryFn: () => apiFetch<AreaResponse>('/api/door/status'),
    enabled: hasRole('validator', 'admin'),
  })

  return (
    <div className="max-w-2xl py-12">
      <h1 className="font-display text-6xl">{t.account.title}</h1>

      {me.isPending && (
        <p role="status" className="mt-6 text-ink-soft">
          {t.account.loading}
        </p>
      )}
      {me.isError && (
        <p role="alert" className="mt-6 text-alert">
          {t.account.loadError(me.error.message)}
        </p>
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

      {door.data && (
        <p className="mt-6 text-sm">
          <span className="font-semibold text-ink">{t.account.doorArea}</span> {door.data.message}
        </p>
      )}

      <p className="mt-8">
        <Link to="/tickets" className="btn-primary inline-block">
          {t.account.ticketsLink}
        </Link>
      </p>
    </div>
  )
}
