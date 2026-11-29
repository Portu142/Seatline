import { t } from '../i18n'
import { formatCountdown } from '../lib/countdown'
import { MAX_SEATS } from '../lib/selection'

/** A hold lasts 10 minutes; the bar under the countdown is measured against it. */
const HOLD_SECONDS = 600

interface HoldPanelProps {
  /** Labels of the chosen seats, in map order ("E10"). */
  seatNames: string[]
  /** Formatted total for the chosen seats. */
  total: string
  /** Seconds left on the live hold, when the chosen seats are exactly the held ones. */
  remaining: number | null
  /** A live hold exists but the selection differs from it: continuing replaces it. */
  holdDiffers: boolean
  anonymous: boolean
  /** Sign-in state still being restored. */
  waiting: boolean
  closed: boolean
  holding: boolean
  paying: boolean
  onContinue: () => void
  onPay: () => void
}

/** Chosen seats, total and the main action: beside the map on desktop, pinned under it on mobile. */
export function HoldPanel({
  seatNames,
  total,
  remaining,
  holdDiffers,
  anonymous,
  waiting,
  closed,
  holding,
  paying,
  onContinue,
  onPay,
}: HoldPanelProps) {
  const count = seatNames.length
  const held = remaining !== null && remaining > 0
  const lastMinute = held && remaining <= 60

  return (
    <section aria-labelledby="hold-panel-title">
      <div className="lg:border-t-2 lg:border-ink lg:pt-4">
        <div className="flex items-baseline justify-between gap-4">
          <h2 id="hold-panel-title" className="text-sm font-semibold">
            {t.screening.summary}
          </h2>
          {count > 0 && <span className="text-sm text-ink-soft">{t.screening.seatCount(count)}</span>}
        </div>

        {count === 0 ? (
          <p className="mt-1 text-sm text-ink-soft">{t.screening.empty(MAX_SEATS)}</p>
        ) : (
          // Mobile: chips and total share one line so the pinned panel stays short. Desktop: stacked.
          <div className="mt-2 flex items-center justify-between gap-4 lg:block">
            <ul className="flex min-w-0 gap-1.5 overflow-x-auto lg:flex-wrap" aria-label={t.screening.summary}>
              {seatNames.map((name) => (
                <li
                  key={name}
                  className="shrink-0 rounded-sm bg-ticket px-1.5 py-0.5 font-display text-lg text-on-ticket"
                >
                  {name}
                </li>
              ))}
            </ul>
            <p className="shrink-0 lg:mt-3 lg:flex lg:items-baseline lg:justify-between lg:border-t lg:border-rule lg:pt-3">
              <span className="sr-only text-sm text-ink-soft lg:not-sr-only">{t.screening.total}</span>
              <span className="font-display text-2xl lg:text-3xl">{total}</span>
            </p>
          </div>
        )}

        {held && (
          <div className="mt-2 lg:mt-3">
            <div className="flex items-baseline justify-between">
              <span className="text-sm text-ink-soft">{t.screening.heldFor}</span>
              <span
                role="timer"
                aria-label={t.screening.countdownLabel(formatCountdown(remaining))}
                className={`font-display text-3xl ${lastMinute ? 'text-alert' : ''}`}
              >
                {formatCountdown(remaining)}
              </span>
            </div>
            <span className="mt-1.5 block h-1 overflow-hidden rounded-[1px] bg-paper-2" aria-hidden="true">
              <span
                className={`block h-full origin-left transition-transform duration-1000 ease-linear ${
                  lastMinute ? 'bg-alert' : 'bg-ink'
                }`}
                style={{ transform: `scaleX(${Math.min(1, remaining / HOLD_SECONDS)})` }}
              />
            </span>
          </div>
        )}

        {!closed && (
          <div className="mt-3 lg:mt-4">
            {held ? (
              <button type="button" onClick={onPay} disabled={paying} className="btn-primary w-full">
                {paying ? t.screening.openingPayment : t.screening.pay(total)}
              </button>
            ) : (
              <button
                type="button"
                onClick={onContinue}
                disabled={count === 0 || holding || waiting}
                className="btn-primary w-full"
              >
                {holding ? t.screening.holding : t.screening.continue}
              </button>
            )}
            {!held && anonymous && count > 0 && <p className="mt-2 text-xs text-ink-soft">{t.screening.signInFirst}</p>}
            {!held && holdDiffers && count > 0 && (
              <p className="mt-2 text-xs text-ink-soft">{t.screening.changeHint}</p>
            )}
          </div>
        )}
      </div>
    </section>
  )
}
