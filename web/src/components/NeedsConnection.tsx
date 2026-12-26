import { useState } from 'react'
import { t } from '../i18n'

/** In place of a page that could not open: only the door works without a connection. */
export function NeedsConnection({ onRetry }: { onRetry: () => unknown }) {
  const [trying, setTrying] = useState(false)
  const retry = async () => {
    setTrying(true)
    await onRetry()
    setTrying(false)
  }
  return (
    <section className="py-24">
      <h1 className="font-display text-4xl">{t.connection.title}</h1>
      <p className="mt-4 text-ink-soft">{t.connection.body}</p>
      <button type="button" onClick={() => void retry()} disabled={trying} className="btn-secondary mt-6 min-h-11">
        {t.errors.retry}
      </button>
    </section>
  )
}

/** For a page whose code could not be downloaded. The browser does not ask for it again until the page reloads. */
export const PageNotLoaded = () => <NeedsConnection onRetry={() => window.location.reload()} />
