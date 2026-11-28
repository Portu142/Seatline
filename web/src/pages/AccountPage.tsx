import { useQuery } from '@tanstack/react-query'
import { authApi, apiFetch, type AreaResponse } from '../lib/api'
import { useAuth } from '../auth/useAuth'

const roleLabels: Record<string, string> = {
  customer: 'Customer',
  admin: 'Box office (admin)',
  validator: 'Door staff (validator)',
}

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
      <h1 className="font-display text-6xl">My account</h1>

      {me.isPending && (
        <p role="status" className="mt-6 text-ink-soft">
          Loading your profile…
        </p>
      )}
      {me.isError && (
        <p role="alert" className="mt-6 text-alert">
          Could not load your profile: {me.error.message}
        </p>
      )}

      {me.data && (
        <dl className="mt-8 divide-y divide-rule border-y border-rule">
          <div className="flex justify-between gap-4 py-4">
            <dt className="text-ink-soft">Name</dt>
            <dd className="font-medium text-ink">{me.data.displayName}</dd>
          </div>
          <div className="flex justify-between gap-4 py-4">
            <dt className="text-ink-soft">Email</dt>
            <dd className="font-medium text-ink">{me.data.email}</dd>
          </div>
          <div className="flex justify-between gap-4 py-4">
            <dt className="text-ink-soft">Role</dt>
            <dd className="flex flex-wrap justify-end gap-2">
              {me.data.roles.map((role) => (
                <span key={role} className="rounded-sm bg-stub px-2.5 py-1 text-xs font-semibold text-[#1c2754]">
                  {roleLabels[role] ?? role}
                </span>
              ))}
            </dd>
          </div>
        </dl>
      )}

      {door.data && (
        <p className="mt-6 text-sm">
          <span className="font-semibold text-ink">Door area:</span> {door.data.message}
        </p>
      )}

      <p className="mt-8 text-sm text-ink-soft">Your tickets will show up here once ticket sales open.</p>
    </div>
  )
}
