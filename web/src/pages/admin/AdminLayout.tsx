import { NavLink, Outlet } from 'react-router'

const tabClass = ({ isActive }: { isActive: boolean }) =>
  `border-b-2 px-3 py-2 text-sm font-medium ${
    isActive ? 'border-gold-400 text-white' : 'border-transparent text-ink-400 hover:text-white'
  }`

export function AdminLayout() {
  return (
    <div className="py-10">
      <p className="text-sm font-semibold tracking-widest text-gold-400 uppercase">Admin only</p>
      <h1 className="mt-2 text-3xl font-bold text-white">Box office</h1>
      <nav aria-label="Admin sections" className="mt-6 flex gap-2 border-b border-ink-800">
        <NavLink to="/admin/movies" className={tabClass}>
          Movies
        </NavLink>
        <NavLink to="/admin/screenings" className={tabClass}>
          Screenings
        </NavLink>
      </nav>
      <div className="mt-6">
        <Outlet />
      </div>
    </div>
  )
}
