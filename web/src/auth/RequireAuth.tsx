import type { ReactNode } from 'react'
import { Link, Navigate, useLocation } from 'react-router'
import { NeedsConnection } from '../components/NeedsConnection'
import { t } from '../i18n'
import type { Role } from '../lib/api'
import { useAuth } from './useAuth'

interface Props {
  children: ReactNode
  /** If set, the user needs at least one of these roles. */
  roles?: Role[]
  /** The page works without a connection, for the person this phone remembers. */
  offline?: boolean
}

export function RequireAuth({ children, roles, offline = false }: Props) {
  const { status, user, hasRole, retry } = useAuth()
  const location = useLocation()

  if (status === 'loading') {
    return (
      <p role="status" className="py-24 text-center text-ink-soft">
        {t.auth.restoring}
      </p>
    )
  }

  if (status === 'offline' && !(offline && user)) return <NeedsConnection why={t.connection.noAnswer} onRetry={retry} />

  if (status === 'anonymous') {
    return <Navigate to="/login" replace state={{ from: location.pathname + location.search }} />
  }

  if (roles && !hasRole(...roles)) {
    return (
      <section className="py-24">
        <h1 className="font-display text-6xl">{t.auth.staffOnly}</h1>
        <p className="mt-4 text-ink-soft">{t.auth.missingRole(roles.map((role) => t.roles[role]).join(t.auth.or))}</p>
        <div className="mt-8 flex flex-wrap items-center gap-3">
          <Link to="/" className="btn-primary">
            {t.notFound.home}
          </Link>
          <Link to="/account" className="btn-secondary">
            {t.layout.account}
          </Link>
        </div>
      </section>
    )
  }

  return children
}
