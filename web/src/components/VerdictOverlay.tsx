import { useEffect, useRef } from 'react'
import { t } from '../i18n'
import { verdictView, type VerdictTone } from '../lib/door'
import type { LocalVerdict } from '../lib/offlineDoor/types'

interface Props {
  verdict: LocalVerdict
  /** Called once, after the verdict has been on screen long enough or when staff tap it away. */
  onDone: () => void
}

/** How long a verdict stays up before the door goes back to scanning, unless it has to be read (`VerdictView.stays`). */
export const VERDICT_MS = 2_500

const VIBRATION_NOT_VALID = [80, 60, 80]

/** Reduced motion means colour only: no animation and no vibration. */
const prefersReducedMotion = () =>
  typeof window.matchMedia === 'function' && window.matchMedia('(prefers-reduced-motion: reduce)').matches

const toneClass: Record<VerdictTone, string> = {
  ok: 'bg-verdict-ok text-on-verdict',
  warn: 'bg-verdict-warn text-on-verdict-warn',
  bad: 'bg-verdict-bad text-on-verdict',
}

/**
 * Full-screen verdict. Valid: a green circle fills and the ticket stub tears off. Already used: amber, a short knock.
 * Not valid: red, a horizontal shake and a vibration where the phone supports it. With "reduce motion" only the colour
 * changes (see index.css) and the phone does not vibrate.
 */
export function VerdictOverlay({ verdict, onDone }: Props) {
  const view = verdictView(verdict)
  const done = useRef(onDone)
  useEffect(() => {
    done.current = onDone
  })

  const dismissRef = useRef<HTMLButtonElement>(null)
  useEffect(() => {
    dismissRef.current?.focus()
  }, [])

  useEffect(() => {
    if (view.tone === 'bad' && typeof navigator.vibrate === 'function' && !prefersReducedMotion()) {
      navigator.vibrate(VIBRATION_NOT_VALID)
    }
    const timer = view.stays ? undefined : window.setTimeout(() => done.current(), VERDICT_MS)
    const onKey = (event: KeyboardEvent) => {
      if (event.key === 'Escape') done.current()
    }
    window.addEventListener('keydown', onKey)
    return () => {
      window.clearTimeout(timer)
      window.removeEventListener('keydown', onKey)
    }
  }, [view.tone, view.stays])

  return (
    <div
      role="alert"
      className={`verdict-in fixed inset-0 z-50 flex flex-col items-center justify-center gap-6 px-6 text-center select-none ${toneClass[view.tone]}`}
    >
      {/* The whole screen is the dismiss target: a tap anywhere goes back to scanning. */}
      <button
        ref={dismissRef}
        type="button"
        onClick={() => done.current()}
        aria-label={t.door.dismiss}
        className="absolute inset-0 cursor-pointer focus-visible:outline-current focus-visible:-outline-offset-8"
      />
      <div
        className={`pointer-events-none flex flex-col items-center gap-6 ${view.tone === 'warn' ? 'verdict-knock' : view.tone === 'bad' ? 'verdict-shake' : ''}`}
      >
        {view.tone === 'ok' ? <ValidMark /> : <VerdictIcon tone={view.tone} unknown={view.stays} />}
        <h2 className="font-display text-7xl uppercase sm:text-8xl">{view.title}</h2>
        {view.detail && <p className="max-w-md text-2xl font-semibold sm:text-3xl">{view.detail}</p>}
        {view.proof && (
          <p className="max-w-md rounded-md border-4 border-current px-4 py-2 text-3xl font-bold sm:text-4xl">
            {view.proof}
          </p>
        )}
      </div>
      <p
        aria-hidden="true"
        className={`pointer-events-none ${view.stays ? 'text-xl font-semibold' : 'text-sm font-medium opacity-80'}`}
      >
        {t.door.dismiss}
      </p>
      {!view.stays && (
        <span
          aria-hidden="true"
          className="verdict-timer absolute bottom-0 left-0 h-1.5 w-full origin-left bg-current opacity-40"
          style={{ animationDuration: `${VERDICT_MS}ms` }}
        />
      )}
    </div>
  )
}

/** A circle that fills with a check mark, over a ticket whose stub tears away along the perforation. */
function ValidMark() {
  return (
    <div aria-hidden="true" className="relative flex flex-col items-center">
      <svg viewBox="0 0 120 120" className="h-24 w-24 sm:h-36 sm:w-36">
        <circle cx="60" cy="60" r="54" fill="none" stroke="currentColor" strokeWidth="6" opacity="0.35" />
        <circle className="verdict-fill" cx="60" cy="60" r="54" fill="currentColor" />
        <path
          className="verdict-check"
          d="M36 62 L53 78 L86 44"
          fill="none"
          stroke="var(--verdict-ok)"
          strokeWidth="10"
          strokeLinecap="round"
          strokeLinejoin="round"
          pathLength={1}
        />
      </svg>
      <div className="mt-5 flex h-14 w-56 drop-shadow-md">
        <div className="flex flex-1 items-center justify-center rounded-l-md bg-ticket font-display text-2xl text-on-ticket">
          SEATLINE
        </div>
        <div className="verdict-stub flex w-16 items-center justify-center rounded-r-md border-l-2 border-dashed border-on-ticket/50 bg-ticket font-display text-xl text-on-ticket">
          ADMIT
        </div>
      </div>
    </div>
  )
}

function VerdictIcon({ tone, unknown }: { tone: 'warn' | 'bad'; unknown?: boolean }) {
  return (
    <svg aria-hidden="true" viewBox="0 0 120 120" className="h-24 w-24 sm:h-36 sm:w-36">
      <circle cx="60" cy="60" r="54" fill="none" stroke="currentColor" strokeWidth="8" />
      {unknown ? (
        // A question mark: this phone cannot tell.
        <path
          d="M44 47 a16 16 0 1 1 24 14 c-6 4 -8 6 -8 13 M60 88 V88.1"
          fill="none"
          stroke="currentColor"
          strokeWidth="9"
          strokeLinecap="round"
        />
      ) : tone === 'warn' ? (
        // A clock hand: this ticket already went in, at a time shown below.
        <path d="M60 30 V62 L80 74" fill="none" stroke="currentColor" strokeWidth="9" strokeLinecap="round" />
      ) : (
        <path
          d="M40 40 L80 80 M80 40 L40 80"
          fill="none"
          stroke="currentColor"
          strokeWidth="10"
          strokeLinecap="round"
        />
      )}
    </svg>
  )
}
