import { Link, NavLink, Outlet, useNavigate } from 'react-router'
import { useAuth } from '../auth/useAuth'
import { t } from '../i18n'
import { Logo } from './Logo'
import { ThemeToggle } from './ThemeToggle'

const navLink = ({ isActive }: { isActive: boolean }) =>
  `relative py-1 text-sm font-medium whitespace-nowrap transition-colors after:absolute after:inset-x-0 after:-bottom-0.5 after:h-0.5 after:origin-left after:bg-ink after:transition-transform after:duration-300 after:ease-out ${
    isActive ? 'text-ink after:scale-x-100' : 'text-ink-soft after:scale-x-0 hover:text-ink'
  }`

export function Layout() {
  const { user, hasRole, logout } = useAuth()
  const navigate = useNavigate()

  return (
    <div className="flex min-h-screen flex-col">
      <a
        href="#main"
        className="sr-only focus:not-sr-only focus:absolute focus:top-2 focus:left-2 focus:z-10 focus:bg-paper focus:px-3 focus:py-2"
      >
        {t.layout.skipToContent}
      </a>
      <header className="border-b border-rule">
        <nav
          aria-label={t.layout.mainNav}
          className="mx-auto flex max-w-6xl flex-wrap items-center gap-x-4 gap-y-1 px-4 py-3 sm:gap-x-5 sm:px-6"
        >
          <Link to="/" aria-label={t.layout.home} className="mr-auto flex items-center gap-2 text-ink">
            <Logo className="h-[26px] w-auto" />
            <span className="hidden font-display text-[1.6rem] sm:inline">Seatline</span>
          </Link>
          {user ? (
            <>
              <NavLink to="/tickets" className={navLink}>
                {t.layout.myTickets}
              </NavLink>
              <NavLink to="/account" className={navLink}>
                {t.layout.account}
              </NavLink>
              {hasRole('validator', 'admin') && (
                <NavLink to="/door" className={navLink}>
                  {t.layout.door}
                </NavLink>
              )}
              {hasRole('admin') && (
                <NavLink to="/admin" className={navLink}>
                  {t.layout.boxOffice}
                </NavLink>
              )}
              <button
                type="button"
                onClick={() => void logout().then(() => navigate('/'))}
                className="py-1 text-sm font-medium whitespace-nowrap text-ink-soft transition-colors hover:text-ink"
              >
                {t.layout.signOut}
              </button>
            </>
          ) : (
            <NavLink to="/login" className={navLink}>
              {t.layout.signIn}
            </NavLink>
          )}
          <ThemeToggle />
        </nav>
      </header>

      <main id="main" className="mx-auto w-full max-w-6xl flex-1 px-4 sm:px-6">
        <Outlet />
      </main>

      <footer className="border-t border-rule py-6 text-sm text-ink-soft">
        <p className="mx-auto max-w-6xl px-4 sm:px-6">{t.layout.footer}</p>
      </footer>
    </div>
  )
}
