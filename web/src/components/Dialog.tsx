import { useEffect, useId, useRef, type ReactNode } from 'react'

interface DialogProps {
  open: boolean
  onClose: () => void
  title: string
  children: ReactNode
}

/** Modal built on the native <dialog>: focus is trapped, Escape closes, focus returns to the trigger. */
export function Dialog({ open, onClose, title, children }: DialogProps) {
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

  if (!open) return null

  return (
    <dialog
      ref={ref}
      aria-labelledby={titleId}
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
        if (startedOnBackdrop && event.target === ref.current) onClose()
      }}
      className="m-auto w-full max-w-lg rounded-xl border border-ink-700 bg-ink-900 p-0 text-ink-200 backdrop:bg-black/70"
    >
      <div className="p-6">
        <div className="flex items-start justify-between gap-4">
          <h2 id={titleId} className="text-xl font-bold text-white">
            {title}
          </h2>
          <button
            type="button"
            onClick={onClose}
            aria-label="Close dialog"
            className="rounded-md px-2 py-1 text-ink-400 hover:text-white"
          >
            <span aria-hidden="true">✕</span>
          </button>
        </div>
        <div className="mt-4">{children}</div>
      </div>
    </dialog>
  )
}
