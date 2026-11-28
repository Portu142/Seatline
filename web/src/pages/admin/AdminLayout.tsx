import { NavLink, Outlet } from 'react-router'

const tabClass = ({ isActive }: { isActive: boolean }) =>
  `rounded px-3.5 py-2 text-sm font-medium transition-colors duration-200 ${
    isActive ? 'bg-ink text-paper' : 'text-ink-soft hover:text-ink'
  }`

export function AdminLayout() {
  return (
    <div className="py-12">
      <h1 className="font-display text-6xl">Box office</h1>
      <nav aria-label="Box office sections" className="mt-6 flex gap-1">
        <NavLink to="/admin/movies" className={tabClass}>
          Movies
        </NavLink>
        <NavLink to="/admin/screenings" className={tabClass}>
          Screenings
        </NavLink>
      </nav>
      <div className="mt-10">
        <Outlet />
      </div>
    </div>
  )
}
