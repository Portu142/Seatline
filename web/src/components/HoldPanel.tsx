import type { ReactNode } from 'react'
import { t } from '../i18n'
import { LoadError } from './LoadError'
import { formatCountdown } from '../lib/countdown'
import { MAX_SEATS } from '../lib/selection'

/** A hold lasts 10 minutes; the bar under the countdown is measured against it. */
const HOLD_SECONDS = 600

interface HoldActionProps {
  /** Number of chosen seats. */
  count: number
  /** Formatted total for the chosen seats. */
  total: string
  /** Seconds left on the live hold, when the chosen seats are exactly the held ones. */
  remaining: number | null
  /** A live hold exists but the selection differs from it: continuing replaces it. */
  holdDiffers: boolean
  anonymous: boolean
  /** Sign-in state still being restored. */
  waiting: boolean
  holding: boolean
  paying: boolean
  /**
   * The total is the server's current figure for the selection. False while a change is being priced or after the
   * quote failed: Pay is disabled then, so it never names an amount other than the one that would be charged.
   */
  priceReady?: boolean
  /** Why the quote failed, if it did: a translated note with a retry is shown under Pay. */
  priceError?: unknown
  onRetryPrice?: () => void
  onContinue: () => void
  onPay: () => void
}

/** The main action: pay while the chosen seats are held, otherwise continue to hold them. Shared by both layouts. */
export function HoldAction({
  count,
  total,
  remaining,
  holdDiffers,
  anonymous,
  waiting,
  holding,
  paying,
  priceReady = true,
  priceError,
  onRetryPrice,
  onContinue,
  onPay,
}: HoldActionProps) {
  const held = remaining !== null && remaining > 0
  return (
    <>
      {held ? (
        <button type="button" onClick={onPay} disabled={paying || !priceReady} className="btn-primary w-full">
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
      {held && priceError != null && (
        <LoadError
          className="mt-2 text-sm text-alert"
          message={t.pricing.quoteFailed}
          error={priceError}
          onRetry={onRetryPrice}
        />
      )}
      {!held && anonymous && count > 0 && <p className="mt-2 text-xs text-ink-soft">{t.screening.signInFirst}</p>}
      {!held && holdDiffers && count > 0 && <p className="mt-2 text-xs text-ink-soft">{t.screening.changeHint}</p>}
    </>
  )
}

interface HoldPanelProps {
  /** Labels of the chosen seats, in map order ("E10"). */
  seatNames: string[]
  /** Formatted total for the chosen seats. */
  total: string
  /** Seconds left on the live hold, when the chosen seats are exactly the held ones. */
  remaining: number | null
  /** Ticket types, coupon and priced totals ({@link PriceBreakdown}); replaces the plain total row when present. */
  details?: ReactNode
  /** The main action ({@link HoldAction}); absent when the screening is closed. */
  action: ReactNode
}

/** Chosen seats, total and the main action: the sidebar beside the map on desktop (phones use MobileBuyBar). */
export function HoldPanel({ seatNames, total, remaining, details, action }: HoldPanelProps) {
  const count = seatNames.length
  const held = remaining !== null && remaining > 0
  const lastMinute = held && remaining <= 60

  return (
    <section aria-labelledby="hold-panel-title">
      <div className="border-t-2 border-ink pt-4">
        <div className="flex items-baseline justify-between gap-4">
          <h2 id="hold-panel-title" className="text-sm font-semibold">
            {t.screening.summary}
          </h2>
          {count > 0 && <span className="text-sm text-ink-soft">{t.screening.seatCount(count)}</span>}
        </div>

        {count === 0 ? (
          <p className="mt-1 text-sm text-ink-soft">{t.screening.empty(MAX_SEATS)}</p>
        ) : (
          <div className="mt-2">
            <ul className="flex flex-wrap gap-1.5" aria-label={t.screening.summary}>
              {seatNames.map((name) => (
                <li
                  key={name}
                  className="shrink-0 rounded-sm bg-ticket px-1.5 py-0.5 font-display text-lg text-on-ticket"
                >
                  {name}
                </li>
              ))}
            </ul>
            {details ? (
              <div className="mt-3 border-t border-rule pt-3">{details}</div>
            ) : (
              <p className="mt-3 flex items-baseline justify-between border-t border-rule pt-3">
                <span className="text-sm text-ink-soft">{t.screening.total}</span>
                <span className="font-display text-3xl">{total}</span>
              </p>
            )}
          </div>
        )}

        {held && (
          <div className="mt-3">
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

        {action && <div className="mt-4">{action}</div>}
      </div>
    </section>
  )
}
