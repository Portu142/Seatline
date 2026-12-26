import { Link, useLocation } from 'react-router'
import { useAuth } from '../auth/useAuth'
import { EmptyRow } from '../components/EmptyRow'
import { t } from '../i18n'

export function NotFoundPage() {
  const { pathname } = useLocation()
  const { user } = useAuth()
  return (
    <section className="grid items-center gap-10 py-14 sm:py-20 md:grid-cols-[minmax(0,1fr)_minmax(0,22rem)] md:gap-16">
      <div>
        <h1 className="font-display text-6xl sm:text-7xl">{t.notFound.title}</h1>
        <p className="mt-6 max-w-prose text-ink-soft">{t.notFound.body}</p>
        <p className="mt-2 text-sm text-ink-soft">
          {t.notFound.address} <span className="font-medium [overflow-wrap:anywhere] text-ink">{pathname}</span>
        </p>
        <div className="mt-8 flex flex-wrap items-center gap-3">
          <Link to="/" className="btn-primary">
            {t.notFound.home}
          </Link>
          {user && (
            <Link to="/tickets" className="btn-secondary">
              {t.layout.myTickets}
            </Link>
          )}
        </div>
      </div>
      <EmptyRow yours={5} className="w-full max-w-88 text-ink max-md:order-first" />
    </section>
  )
}
