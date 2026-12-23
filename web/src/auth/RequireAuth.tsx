import type { ReactNode } from 'react'
import { Navigate, useLocation } from 'react-router'
import { t } from '../i18n'
import type { Role } from '../lib/api'
import { useAuth } from './useAuth'

interface Props {
  children: ReactNode
  /** If set, the user needs at least one of these roles. */
  roles?: Role[]
}

export function RequireAuth({ children, roles }: Props) {
  const { status, hasRole } = useAuth()
  const location = useLocation()

  if (status === 'loading') {
    return (
      <p role="status" className="py-24 text-center text-ink-soft">
        {t.auth.restoring}
      </p>
    )
  }

  if (status === 'anonymous') {
    return <Navigate to="/login" replace state={{ from: location.pathname + location.search }} />
  }

  if (roles && !hasRole(...roles)) {
    return (
      <section className="py-24">
        <h1 className="font-display text-6xl">{t.auth.staffOnly}</h1>
        <p className="mt-4 text-ink-soft">{t.auth.missingRole(roles.map((role) => t.roles[role]).join(t.auth.or))}</p>
      </section>
    )
  }

  return children
}
