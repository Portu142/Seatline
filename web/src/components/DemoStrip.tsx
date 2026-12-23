import { t } from '../i18n'
import { formatShortDate, formatTime } from '../lib/dates'
import { useDemo } from '../lib/demo'

/** Tells every visitor of a public demo that it resets itself; renders nothing anywhere else. */
export function DemoStrip() {
  const { publicDemo, resetEveryHours, nextResetAt } = useDemo()
  if (!publicDemo) return null

  const next = nextResetAt ? `${formatShortDate(nextResetAt)}, ${formatTime(nextResetAt)}` : null
  return (
    <section aria-label={t.demo.label} className="border-b border-rule bg-paper-2 py-2 text-sm text-ink">
      <p className="mx-auto max-w-6xl px-4 sm:px-6">{t.demo.strip(resetEveryHours ?? 24, next)}</p>
    </section>
  )
}
