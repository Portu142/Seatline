import { Suspense } from 'react'
import { Navigate, Route, Routes } from 'react-router'
import { DOOR_ROLES } from './auth/doorStaff'
import { RequireAuth } from './auth/RequireAuth'
import { Layout } from './components/Layout'
import { lazyPage } from './lib/lazyPage'
import { AccountPage } from './pages/AccountPage'
import { HomePage } from './pages/HomePage'
import { LoginPage } from './pages/LoginPage'
import { NotFoundPage } from './pages/NotFoundPage'
import { OrderPage } from './pages/OrderPage'
import { ScreeningPage } from './pages/ScreeningPage'
import { SimulatedPaymentPage } from './pages/SimulatedPaymentPage'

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
const TicketsPage = lazyPage(() => import('./pages/TicketsPage'), 'TicketsPage')

export function App() {
  return (
    <Routes>
      <Route element={<Layout />}>
        <Route index element={<HomePage />} />
        <Route path="login" element={<LoginPage />} />
        <Route path="screenings/:id" element={<ScreeningPage />} />
        <Route
          path="pay/simulated/:orderId"
          element={
            <RequireAuth>
              <SimulatedPaymentPage />
            </RequireAuth>
          }
        />
        <Route
          path="orders/:id"
          element={
            <RequireAuth>
              <OrderPage />
            </RequireAuth>
          }
        />
        <Route
          path="tickets"
          element={
            <RequireAuth>
              <Suspense fallback={null}>
                <TicketsPage />
              </Suspense>
            </RequireAuth>
          }
        />
        <Route
          path="account"
          element={
            <RequireAuth>
              <AccountPage />
            </RequireAuth>
          }
        />
        <Route
          path="door"
          element={
            <RequireAuth roles={DOOR_ROLES} offline>
              <Suspense fallback={null}>
                <DoorPage />
              </Suspense>
            </RequireAuth>
          }
        />
        <Route
          path="admin"
          element={
            <RequireAuth roles={['admin']}>
              <Suspense fallback={null}>
                <AdminLayout />
              </Suspense>
            </RequireAuth>
          }
        >
          <Route index element={<Navigate to="overview" replace />} />
          <Route
            path="overview"
            element={
              <Suspense fallback={null}>
                <OverviewPage />
              </Suspense>
            }
          />
          <Route
            path="sell"
            element={
              <Suspense fallback={null}>
                <SellPage />
              </Suspense>
            }
          />
          <Route
            path="movies"
            element={
              <Suspense fallback={null}>
                <MoviesPage />
              </Suspense>
            }
          />
          <Route
            path="screenings"
            element={
              <Suspense fallback={null}>
                <ScreeningsPage />
              </Suspense>
            }
          />
          <Route
            path="halls"
            element={
              <Suspense fallback={null}>
                <HallsPage />
              </Suspense>
            }
          />
          <Route
            path="halls/new"
            element={
              <Suspense fallback={null}>
                <HallEditorPage />
              </Suspense>
            }
          />
          <Route
            path="halls/:id"
            element={
              <Suspense fallback={null}>
                <HallEditorPage />
              </Suspense>
            }
          />
          <Route
            path="occupancy"
            element={
              <Suspense fallback={null}>
                <OccupancyPage />
              </Suspense>
            }
          />
          <Route
            path="sales"
            element={
              <Suspense fallback={null}>
                <SalesPage />
              </Suspense>
            }
          />
          <Route
            path="orders"
            element={
              <Suspense fallback={null}>
                <OrdersPage />
              </Suspense>
            }
          />
          <Route
            path="activity"
            element={
              <Suspense fallback={null}>
                <ActivityPage />
              </Suspense>
            }
          />
          <Route
            path="emails"
            element={
              <Suspense fallback={null}>
                <EmailsPage />
              </Suspense>
            }
          />
          <Route
            path="tariffs"
            element={
              <Suspense fallback={null}>
                <TariffsPage />
              </Suspense>
            }
          />
          <Route
            path="coupons"
            element={
              <Suspense fallback={null}>
                <CouponsPage />
              </Suspense>
            }
          />
          <Route
            path="users"
            element={
              <Suspense fallback={null}>
                <UsersPage />
              </Suspense>
            }
          />
        </Route>
        <Route path="*" element={<NotFoundPage />} />
      </Route>
    </Routes>
  )
}
