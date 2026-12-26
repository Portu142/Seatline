import { t } from '../i18n'
import { noticeOf, type Notice } from '../lib/offlineDoor/notice'
import type { SavedPage } from '../lib/offlineDoor/savedPage'
import type { DoorState } from '../lib/offlineDoor/session'

interface Props {
  state: DoorState
  saved: SavedPage
  /** The signed-in person: the others whose admissions wait here are named. */
  staffId: string
  onSend: () => void
  /** Goes to the list of conflicts, which is below the camera. */
  onReview: () => void
}

/** Who checks the tickets now, with which list, and what waits to be sent. */
export function DoorConnection({ state, saved, staffId, onSend, onReview }: Props) {
  const { tone, text, note } = noticeOf(state, staffId, saved)
  const toReview = state.conflicts.length
  const canSend = state.connected && state.answered && state.waiting.length > 0
  return (
    <div
      className={`mt-2 flex items-center gap-2.5 text-sm ${
        tone === 'warn' ? 'rounded bg-verdict-warn px-3 py-2 text-on-verdict-warn' : 'text-ink-soft'
      }`}
    >
      {/* No tick while there is something to look at. */}
      <NoticeIcon icon={toReview > 0 ? 'warn' : tone} large={tone === 'warn'} />
      <div className="min-w-0 flex-1">
        <p role="status" className={tone === 'warn' ? 'font-semibold' : tone === 'done' ? 'inline' : ''}>
          {text}
        </p>
        {note && <p className={tone === 'done' ? 'inline' : ''}> {note}</p>}
      </div>
      {(toReview > 0 || canSend) && (
        <div className="flex shrink-0 flex-col gap-2">
          {toReview > 0 && (
            <button
              type="button"
              onClick={onReview}
              // The amber is the same in both themes, and the colours of the button are not.
              className={`btn-secondary min-h-11 ${tone === 'warn' ? 'border-current! text-on-verdict-warn!' : ''}`}
            >
              {t.door.conflicts.review(toReview)}
            </button>
          )}
          {canSend && (
            <button type="button" onClick={onSend} disabled={state.sending} className="btn-secondary min-h-11">
              {state.sending ? t.door.offline.sending : t.door.offline.send}
            </button>
          )}
        </div>
      )}
    </div>
  )
}

function NoticeIcon({ icon, large }: { icon: Notice['tone']; large: boolean }) {
  return (
    <svg
      aria-hidden="true"
      viewBox="0 0 24 24"
      className={large ? 'size-6 shrink-0' : 'size-4 shrink-0'}
      fill="none"
      stroke="currentColor"
      strokeWidth="2.2"
      strokeLinecap="round"
      strokeLinejoin="round"
    >
      {icon === 'warn' ? (
        <path d="M12 4 L21.5 20 H2.5 Z M12 10 V14 M12 17 V17.1" />
      ) : icon === 'done' ? (
        <path d="M4 12.5 L9.5 18 L20 6.5" />
      ) : (
        // Arrows both ways: the phone and the server are catching up.
        <path d="M8 4 V19 M4 8 L8 4 L12 8 M16 20 V5 M12 16 L16 20 L20 16" />
      )}
    </svg>
  )
}
