import { Link } from 'react-router'
import { t } from '../i18n'

export function NotFoundPage() {
  return (
    <section className="py-24">
      <h1 className="font-display text-6xl sm:text-7xl">{t.notFound.title}</h1>
      <p className="mt-4 text-ink-soft">{t.notFound.body}</p>
      <Link to="/" className="btn-primary mt-8 inline-block">
        {t.notFound.home}
      </Link>
    </section>
  )
}
