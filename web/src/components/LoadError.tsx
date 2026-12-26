import { useMemo } from 'react'
import { t } from '../i18n'
import { humanError } from '../lib/errors'

interface LoadErrorProps {
  /** What could not be done, e.g. "Could not load your tickets."; the reason alone when left out. */
  message?: string
  error: unknown
  onRetry?: () => void
  className?: string
}

/** A failed load: what failed and why in plain words, with an optional "Try again". */
export function LoadError({ message, error, onRetry, className }: LoadErrorProps) {
  // Computed once per error: humanError logs the original, which must not repeat on every render.
  const reason = useMemo(() => humanError(error), [error])
  return (
    <div role="alert" className={className}>
      <p>{message ? `${message} ${reason}` : reason}</p>
      {onRetry && (
        <button type="button" onClick={onRetry} className="mt-1 py-1 text-sm font-medium underline underline-offset-4">
          {t.errors.retry}
        </button>
      )}
    </div>
  )
}
