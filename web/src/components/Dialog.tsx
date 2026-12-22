import { useEffect, useId, useRef, type ReactNode } from 'react'
import { t } from '../i18n'

interface DialogProps {
  open: boolean
  onClose: () => void
  title: string
  children: ReactNode
  /** `wide` for content that needs room, such as an email body. */
  size?: 'normal' | 'wide'
  /** While true Escape, the backdrop and the close button do nothing (a request is in flight). */
  locked?: boolean
}

/** Modal built on the native <dialog>: focus is trapped, Escape closes, focus returns to the trigger. */
export function Dialog({ open, onClose, title, children, size = 'normal', locked = false }: DialogProps) {
  const ref = useRef<HTMLDialogElement>(null)
  const pressedOnBackdrop = useRef(false)
  const titleId = useId()

  useEffect(() => {
    const dialog = ref.current
    if (!dialog || !open) return
    const trigger = document.activeElement instanceof HTMLElement ? document.activeElement : null
    if (!dialog.open) dialog.showModal()
    return () => {
      if (dialog.open) dialog.close()
      trigger?.focus()
    }
  }, [open])

  // `cancel` alone is not enough: Chromium ignores preventDefault on it after repeated Escape presses. Listening on
  // the window because focus leaves the dialog when the button that had it is disabled.
  useEffect(() => {
    if (!open || !locked) return
    const holdEscape = (event: KeyboardEvent) => {
      if (event.key === 'Escape') event.preventDefault()
    }
    window.addEventListener('keydown', holdEscape, true)
    return () => window.removeEventListener('keydown', holdEscape, true)
  }, [open, locked])

  if (!open) return null

  return (
    <dialog
      ref={ref}
      aria-labelledby={titleId}
      onCancel={(event) => {
        if (locked) event.preventDefault()
      }}
      onClose={() => {
        // StrictMode re-runs the effect (open, close, open); the stale close event must not dismiss the dialog.
        if (!ref.current?.open) onClose()
      }}
      onMouseDown={(event) => {
        pressedOnBackdrop.current = event.target === ref.current
      }}
      onClick={(event) => {
        // Close only when the whole click happened on the backdrop: a text selection that starts in an input
        // and ends outside the dialog must not dismiss the form.
        const startedOnBackdrop = pressedOnBackdrop.current
        pressedOnBackdrop.current = false
        if (!locked && startedOnBackdrop && event.target === ref.current) onClose()
      }}
      className={`m-auto w-[calc(100%-2rem)] ${size === 'wide' ? 'max-w-3xl' : 'max-w-lg'} rounded-md border border-rule bg-paper p-0 text-ink shadow-[0_24px_60px_-20px_rgb(0_0_0/0.45)]`}
    >
      <div className="p-6">
        <div className="flex items-start justify-between gap-4">
          <h2 id={titleId} className="font-display text-3xl">
            {title}
          </h2>
          <button
            type="button"
            onClick={onClose}
            disabled={locked}
            aria-label={t.dialog.close}
            className="rounded px-2 py-1 text-ink-soft transition-colors hover:text-ink"
          >
            <span aria-hidden="true">✕</span>
          </button>
        </div>
        <div className="mt-4">{children}</div>
      </div>
    </dialog>
  )
}
