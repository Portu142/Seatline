import { Suspense, type ReactNode } from 'react'
import { Navigate, Route, Routes } from 'react-router'
import { DOOR_ROLES } from './auth/doorStaff'
import { RequireAuth } from './auth/RequireAuth'
import { Layout } from './components/Layout'
import { PageLoading } from './components/PageLoading'
import { lazyPage } from './lib/lazyPage'
import { HomePage } from './pages/HomePage'
import { NotFoundPage } from './pages/NotFoundPage'
import { ScreeningPage } from './pages/ScreeningPage'

// ScreeningPage stays eager: the seat map is the core customer page, and lazy loading it cost the >= 90 mobile score.

// The door page carries the SignalR client and, once the camera starts, a QR reader.
const DoorPage = lazyPage(() => import('./pages/DoorPage'), 'DoorPage')
// The admin console is for one role: its pages stay out of the bundle everyone downloads.
const AdminLayout = lazyPage(() => import('./pages/admin/AdminLayout'), 'AdminLayout')
const MoviesPage = lazyPage(() => import('./pages/admin/MoviesPage'), 'MoviesPage')
const ScreeningsPage = lazyPage(() => import('./pages/admin/ScreeningsPage'), 'ScreeningsPage')
const HallsPage = lazyPage(() => import('./pages/admin/HallsPage'), 'HallsPage')
const HallEditorPage = lazyPage(() => import('./pages/admin/HallEditorPage'), 'HallEditorPage')
const OccupancyPage = lazyPage(() => import('./pages/admin/OccupancyPage'), 'OccupancyPage')
const OverviewPage = lazyPage(() => import('./pages/admin/OverviewPage'), 'OverviewPage')
const SalesPage = lazyPage(() => import('./pages/admin/SalesPage'), 'SalesPage')
const SellPage = lazyPage(() => import('./pages/admin/SellPage'), 'SellPage')
const OrdersPage = lazyPage(() => import('./pages/admin/OrdersPage'), 'OrdersPage')
const ActivityPage = lazyPage(() => import('./pages/admin/ActivityPage'), 'ActivityPage')
const EmailsPage = lazyPage(() => import('./pages/admin/EmailsPage'), 'EmailsPage')
const TariffsPage = lazyPage(() => import('./pages/admin/TariffsPage'), 'TariffsPage')
const CouponsPage = lazyPage(() => import('./pages/admin/CouponsPage'), 'CouponsPage')
const UsersPage = lazyPage(() => import('./pages/admin/UsersPage'), 'UsersPage')
// Neither the billboard nor a screening needs the sign-in form and its validation, or what comes after paying.
const LoginPage = lazyPage(() => import('./pages/LoginPage'), 'LoginPage')
const AccountPage = lazyPage(() => import('./pages/AccountPage'), 'AccountPage')
const OrderPage = lazyPage(() => import('./pages/OrderPage'), 'OrderPage')
const SimulatedPaymentPage = lazyPage(() => import('./pages/SimulatedPaymentPage'), 'SimulatedPaymentPage')
const CookiesPage = lazyPage(() => import('./pages/CookiesPage'), 'CookiesPage')
const TicketsPage = lazyPage(() => import('./pages/TicketsPage'), 'TicketsPage')

/** Each page waits on its own, so a slow one never blanks what is around it. */
const page = (element: ReactNode) => <Suspense fallback={<PageLoading />}>{element}</Suspense>

export function App() {
  return (
    <Routes>
      <Route element={<Layout />}>
        <Route index element={<HomePage />} />
        <Route path="login" element={page(<LoginPage />)} />
        <Route path="cookies" element={page(<CookiesPage />)} />
        <Route path="screenings/:id" element={<ScreeningPage />} />
        <Route path="pay/simulated/:orderId" element={<RequireAuth>{page(<SimulatedPaymentPage />)}</RequireAuth>} />
        <Route path="orders/:id" element={<RequireAuth>{page(<OrderPage />)}</RequireAuth>} />
        <Route path="tickets" element={<RequireAuth>{page(<TicketsPage />)}</RequireAuth>} />
        <Route path="account" element={<RequireAuth>{page(<AccountPage />)}</RequireAuth>} />
        <Route
          path="door"
          element={
            <RequireAuth roles={DOOR_ROLES} offline>
              {page(<DoorPage />)}
            </RequireAuth>
          }
        />
        <Route path="admin" element={<RequireAuth roles={['admin']}>{page(<AdminLayout />)}</RequireAuth>}>
          <Route index element={<Navigate to="overview" replace />} />
          <Route path="overview" element={page(<OverviewPage />)} />
          <Route path="sell" element={page(<SellPage />)} />
          <Route path="movies" element={page(<MoviesPage />)} />
          <Route path="screenings" element={page(<ScreeningsPage />)} />
          <Route path="halls" element={page(<HallsPage />)} />
          <Route path="halls/new" element={page(<HallEditorPage />)} />
          <Route path="halls/:id" element={page(<HallEditorPage />)} />
          <Route path="occupancy" element={page(<OccupancyPage />)} />
          <Route path="sales" element={page(<SalesPage />)} />
          <Route path="orders" element={page(<OrdersPage />)} />
          <Route path="activity" element={page(<ActivityPage />)} />
          <Route path="emails" element={page(<EmailsPage />)} />
          <Route path="tariffs" element={page(<TariffsPage />)} />
          <Route path="coupons" element={page(<CouponsPage />)} />
          <Route path="users" element={page(<UsersPage />)} />
        </Route>
        <Route path="*" element={<NotFoundPage />} />
      </Route>
    </Routes>
  )
}
