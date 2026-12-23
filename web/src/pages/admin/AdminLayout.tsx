import { useQuery } from '@tanstack/react-query'
import { useEffect, useRef } from 'react'
import { NavLink, Outlet, useLocation } from 'react-router'
import { t } from '../../i18n'
import { adminEmailQueryKeys, adminEmailsApi } from '../../lib/adminEmails'

const tabClass = ({ isActive }: { isActive: boolean }) =>
  `rounded px-3 py-2 text-sm whitespace-nowrap sm:px-3.5 font-medium transition-colors duration-200 ${
    isActive ? 'bg-ink text-paper' : 'text-ink-soft hover:text-ink'
  }`

export function AdminLayout() {
  // No polling: the badge is read on opening, on returning to the window and after a retry (the list invalidates it).
  const notices = useQuery({
    queryKey: adminEmailQueryKeys.count,
    queryFn: adminEmailsApi.count,
    staleTime: 0,
    refetchOnWindowFocus: true,
  })
  const failed = notices.data?.failedNotices ?? 0
  const nav = useRef<HTMLElement>(null)
  const { pathname } = useLocation()
  // The tabs can be wider than the page. Only the nav is scrolled: scrollIntoView would move the page too.
  // `failed` widens the Emails tab, which pushes the ones after it.
  useEffect(() => {
    const active = nav.current?.querySelector('[aria-current="page"]')
    if (!nav.current || !active) return
    const frame = nav.current.getBoundingClientRect()
    const tab = active.getBoundingClientRect()
    if (tab.left < frame.left) nav.current.scrollLeft -= frame.left - tab.left
    else if (tab.right > frame.right) nav.current.scrollLeft += tab.right - frame.right
  }, [pathname, failed])
  return (
    <div className="py-8 sm:py-12">
      <h1 className="font-display text-5xl sm:text-6xl">{t.admin.title}</h1>
      <nav ref={nav} aria-label={t.admin.sections} className="mt-4 flex gap-1 overflow-x-auto sm:mt-6">
        <NavLink to="/admin/overview" className={tabClass}>
          {t.admin.overview}
        </NavLink>
        <NavLink to="/admin/sell" className={tabClass}>
          {t.admin.sell}
        </NavLink>
        <NavLink to="/admin/movies" className={tabClass}>
          {t.admin.movies}
        </NavLink>
        <NavLink to="/admin/screenings" className={tabClass}>
          {t.admin.screenings}
        </NavLink>
        <NavLink to="/admin/halls" className={tabClass}>
          {t.admin.halls}
        </NavLink>
        <NavLink to="/admin/occupancy" className={tabClass}>
          {t.admin.occupancy}
        </NavLink>
        <NavLink to="/admin/sales" className={tabClass}>
          {t.admin.sales}
        </NavLink>
        <NavLink to="/admin/orders" className={tabClass}>
          {t.admin.orders}
        </NavLink>
        <NavLink to="/admin/activity" className={tabClass}>
          {t.admin.activity}
        </NavLink>
        <NavLink to="/admin/emails" className={tabClass}>
          {failed > 0 ? `${t.admin.emails} (${failed})` : t.admin.emails}
        </NavLink>
        <NavLink to="/admin/tariffs" className={tabClass}>
          {t.admin.tariffs}
        </NavLink>
        <NavLink to="/admin/coupons" className={tabClass}>
          {t.admin.coupons}
        </NavLink>
        <NavLink to="/admin/users" className={tabClass}>
          {t.admin.users}
        </NavLink>
      </nav>
      <div className="mt-6 sm:mt-10">
        <Outlet />
      </div>
    </div>
  )
}
