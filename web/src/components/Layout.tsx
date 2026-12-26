import { useEffect, useRef, useState } from 'react'
import { flushSync } from 'react-dom'
import { Link, NavLink, Outlet, useLocation, useNavigate } from 'react-router'
import { DOOR_ROLES, isDoorAddress } from '../auth/doorStaff'
import { useAuth } from '../auth/useAuth'
import { t } from '../i18n'
import { waitingHint } from '../lib/offlineDoor/marks'
import { forgetList, loadPhone } from '../lib/offlineDoor/phone'
import { useOnline } from '../lib/useOnline'
import { useStartAtTop } from '../lib/useStartAtTop'
import { AddressMeta } from './AddressMeta'
import { CookieNotice } from './CookieNotice'
import { DemoStrip } from './DemoStrip'
import { ErrorBoundary } from './ErrorBoundary'
import { Logo } from './Logo'
import { MobileMenu } from './MobileMenu'
import { SignOutDialog } from './SignOutDialog'
import { ThemeToggle } from './ThemeToggle'

const navLink = ({ isActive }: { isActive: boolean }) =>
  `relative py-1 text-sm font-medium whitespace-nowrap transition-colors after:absolute after:inset-x-0 after:-bottom-0.5 after:h-0.5 after:origin-left after:bg-ink after:transition-transform after:duration-300 after:ease-out ${
    isActive ? 'text-ink after:scale-x-100' : 'text-ink-soft after:scale-x-0 hover:text-ink'
  }`

/** How long signing out waits for the phone to say what it has to send. */
const ASK_LIMIT_MS = 2_000

export function Layout() {
  const { user, hasRole, logout } = useAuth()
  const navigate = useNavigate()
  // The door says it in its own words.
  const online = useOnline()
  const { pathname } = useLocation()
  useStartAtTop()
  const needsConnection = !online && !isDoorAddress(pathname)
  const navRef = useRef<HTMLElement>(null)
  const [waiting, setWaiting] = useState(0)

  const doorStaff = hasRole(...DOOR_ROLES)
  useEffect(() => {
    // Now, because there may be no connection to load it with when they sign out.
    if (doorStaff) void loadPhone()
  }, [doorStaff])

  const signOut = async () => {
    setWaiting(0)
    const signedOut = logout()
    // After the session ends, so that no request still under way brings the list back.
    if (doorStaff) void forgetList()
    await signedOut
    void navigate('/')
  }

  const askToSignOut = async () => {
    const hint = waitingHint()
    // At the click: the page may close right after it, and nobody should walk away from an open session.
    if (hint === 0) return signOut()
    const counted = loadPhone()
      .then((session) => session?.waiting())
      .then(
        (scans) => scans?.length,
        () => undefined,
      )
    const limit = new Promise<undefined>((resolve) => setTimeout(resolve, ASK_LIMIT_MS))
    const count = (await Promise.race([counted, limit])) ?? hint
    if (count > 0) setWaiting(count)
    else await signOut()
  }

  const stay = () => {
    flushSync(() => setWaiting(0))
    // The mobile menu closed with the button in it, so the dialog had nowhere to give the focus back to.
    if (document.activeElement === document.body) {
      navRef.current?.querySelector<HTMLElement>('button[aria-expanded]')?.focus()
    }
  }

  // The one list of header links; it renders in the inline nav (sm and up) and in the mobile menu.
  const links = (extra: string) => {
    const link = (state: { isActive: boolean }) => `${navLink(state)} ${extra}`
    return user ? (
      <>
        <NavLink to="/tickets" className={link}>
          {t.layout.myTickets}
        </NavLink>
        <NavLink to="/account" className={link}>
          {t.layout.account}
        </NavLink>
        {doorStaff && (
          <NavLink to="/door" className={link}>
            {t.layout.door}
          </NavLink>
        )}
        {hasRole('admin') && (
          <NavLink to="/admin" className={link}>
            {t.layout.boxOffice}
          </NavLink>
        )}
        <button
          type="button"
          onClick={() => void (doorStaff ? askToSignOut() : signOut())}
          className={`py-1 text-sm font-medium whitespace-nowrap text-ink-soft transition-colors hover:text-ink ${extra} text-left`}
        >
          {t.layout.signOut}
        </button>
      </>
    ) : (
      <NavLink to="/login" className={link}>
        {t.layout.signIn}
      </NavLink>
    )
  }

  return (
    <div className="flex min-h-screen flex-col">
      <a
        href="#main"
        className="sr-only focus:not-sr-only focus:absolute focus:top-2 focus:left-2 focus:z-10 focus:bg-paper focus:px-3 focus:py-2"
      >
        {t.layout.skipToContent}
      </a>
      <DemoStrip />
      <header className="relative border-b border-rule">
        <nav
          ref={navRef}
          aria-label={t.layout.mainNav}
          className="mx-auto flex max-w-6xl items-center gap-x-4 px-4 py-3 sm:gap-x-5 sm:px-6"
        >
          <Link to="/" aria-label={t.layout.home} className="mr-auto flex items-center gap-2 text-ink">
            <Logo className="h-[26px] w-auto" />
            <span className="font-display text-[1.6rem]">Seatline</span>
          </Link>
          <div className="hidden items-center gap-x-5 sm:flex">
            {links('')}
            <ThemeToggle />
          </div>
          <MobileMenu>
            <div className="flex flex-col">{links('block w-full border-b border-rule py-3')}</div>
            <div className="mt-3">
              <ThemeToggle />
            </div>
          </MobileMenu>
        </nav>
      </header>

      <CookieNotice />
      <main id="main" tabIndex={-1} className="mx-auto outline-none w-full max-w-6xl flex-1 px-4 sm:px-6">
        <p role="status" className={needsConnection ? 'mt-4 alert' : 'sr-only'}>
          {needsConnection && t.connection.offline}
        </p>
        <AddressMeta />
        <ErrorBoundary resetKey={pathname}>
          <Outlet />
        </ErrorBoundary>
      </main>

      <footer className="border-t border-rule py-6 text-sm text-ink-soft">
        <div className="mx-auto flex max-w-6xl flex-wrap items-center justify-between gap-x-6 gap-y-2 px-4 sm:px-6">
          <p>{t.layout.footer}</p>
          <Link to="/cookies" className="py-1 underline underline-offset-4 hover:text-ink">
            {t.cookies.title}
          </Link>
        </div>
      </footer>
      <SignOutDialog waiting={waiting} onStay={stay} onSignOut={() => void signOut()} />
    </div>
  )
}
