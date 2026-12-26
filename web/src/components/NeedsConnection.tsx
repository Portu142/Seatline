import { useState } from 'react'
import { t } from '../i18n'
import { useOnline } from '../lib/useOnline'

interface Props {
  /** Why the page could not open, unless the browser says that there is no connection. */
  why: string
  onRetry: () => unknown
}

/** In place of a page that could not open. */
export function NeedsConnection({ why, onRetry }: Props) {
  const online = useOnline()
  const [trying, setTrying] = useState(false)
  const retry = async () => {
    setTrying(true)
    await onRetry()
    setTrying(false)
  }
  return (
    <section className="py-24">
      <h1 className="font-display text-4xl">{t.connection.title}</h1>
      <p className="mt-4 text-ink-soft">{online ? why : t.connection.check}</p>
      <button type="button" onClick={() => void retry()} disabled={trying} className="btn-secondary mt-6 min-h-11">
        {t.errors.retry}
      </button>
    </section>
  )
}
