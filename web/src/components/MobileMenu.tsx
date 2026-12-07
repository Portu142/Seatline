import { useEffect, useId, useRef, useState, type ReactNode } from 'react'
import { useLocation } from 'react-router'
import { t } from '../i18n'

/**
 * The header menu below `sm`: a button that opens a panel under the header. It closes on Escape (focus goes back to
 * the button), on a press outside and when the route changes.
 */
export function MobileMenu({ children }: { children: ReactNode }) {
  const [open, setOpen] = useState(false)
  const { pathname } = useLocation()
  const [openedAt, setOpenedAt] = useState(pathname)
  const panelId = useId()
  const rootRef = useRef<HTMLDivElement>(null)
  const buttonRef = useRef<HTMLButtonElement>(null)

  // Route change: close during render so the panel never shows over the next page.
  if (open && openedAt !== pathname) {
    setOpen(false)
  }

  const toggle = () => {
    setOpenedAt(pathname)
    setOpen((value) => !value)
  }

  useEffect(() => {
    if (!open) return
    const onKeyDown = (event: KeyboardEvent) => {
      if (event.key !== 'Escape') return
      setOpen(false)
      buttonRef.current?.focus()
    }
    const onPointerDown = (event: PointerEvent) => {
      if (event.target instanceof Node && !rootRef.current?.contains(event.target)) setOpen(false)
    }
    document.addEventListener('keydown', onKeyDown)
    document.addEventListener('pointerdown', onPointerDown)
    return () => {
      document.removeEventListener('keydown', onKeyDown)
      document.removeEventListener('pointerdown', onPointerDown)
    }
  }, [open])

  return (
    <div ref={rootRef} className="sm:hidden">
      <button
        ref={buttonRef}
        type="button"
        aria-expanded={open}
        aria-controls={panelId}
        aria-label={t.layout.menu}
        onClick={toggle}
        className="grid size-9 place-items-center rounded-full border-[1.5px] border-rule text-ink transition-colors hover:border-ink-soft"
      >
        <svg
          viewBox="0 0 24 24"
          className="size-[18px]"
          fill="none"
          stroke="currentColor"
          strokeWidth="2"
          strokeLinecap="round"
          aria-hidden="true"
        >
          {open ? <path d="M6 6l12 12M18 6L6 18" /> : <path d="M4 7h16M4 12h16M4 17h16" />}
        </svg>
      </button>
      <div
        id={panelId}
        hidden={!open}
        className="absolute inset-x-0 top-full z-20 border-b border-rule bg-paper px-4 pb-4"
        onClick={(event) => {
          // Any link or button inside (a page, sign out) is an action that ends the menu's job.
          if (event.target instanceof Element && event.target.closest('a, button')) setOpen(false)
        }}
      >
        {open && children}
      </div>
    </div>
  )
}
