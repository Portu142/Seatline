import { lazy, Suspense } from 'react'
import { Navigate, Route, Routes } from 'react-router'
import { DOOR_ROLES } from './auth/doorStaff'
import { RequireAuth } from './auth/RequireAuth'
import { Layout } from './components/Layout'
import { PageNotLoaded } from './components/NeedsConnection'
import { AccountPage } from './pages/AccountPage'
import { HomePage } from './pages/HomePage'
import { LoginPage } from './pages/LoginPage'
import { NotFoundPage } from './pages/NotFoundPage'
import { OrderPage } from './pages/OrderPage'
import { ScreeningPage } from './pages/ScreeningPage'
import { SimulatedPaymentPage } from './pages/SimulatedPaymentPage'

// ScreeningPage stays eager: the seat map is the core customer page, and lazy loading it cost the >= 90 mobile score.

/** In place of a page whose code did not arrive: no connection, or a file that a newer version took away. */
const notLoaded = () => ({ default: PageNotLoaded })

// The door page carries the SignalR client and, once the camera starts, a QR reader.
const DoorPage = lazy(() =>
  import('./pages/DoorPage').then((module) => ({ default: module.DoorPage })).catch(notLoaded),
)
// The admin console is for one role: its pages stay out of the bundle everyone downloads.
const AdminLayout = lazy(() =>
  import('./pages/admin/AdminLayout').then((module) => ({ default: module.AdminLayout })).catch(notLoaded),
)
const MoviesPage = lazy(() =>
  import('./pages/admin/MoviesPage').then((module) => ({ default: module.MoviesPage })).catch(notLoaded),
)
const ScreeningsPage = lazy(() =>
  import('./pages/admin/ScreeningsPage').then((module) => ({ default: module.ScreeningsPage })).catch(notLoaded),
)
const HallsPage = lazy(() =>
  import('./pages/admin/HallsPage').then((module) => ({ default: module.HallsPage })).catch(notLoaded),
)
const HallEditorPage = lazy(() =>
  import('./pages/admin/HallEditorPage').then((module) => ({ default: module.HallEditorPage })).catch(notLoaded),
)
const OccupancyPage = lazy(() =>
  import('./pages/admin/OccupancyPage').then((module) => ({ default: module.OccupancyPage })).catch(notLoaded),
)
const OverviewPage = lazy(() =>
  import('./pages/admin/OverviewPage').then((module) => ({ default: module.OverviewPage })).catch(notLoaded),
)
const SalesPage = lazy(() =>
  import('./pages/admin/SalesPage').then((module) => ({ default: module.SalesPage })).catch(notLoaded),
)
const SellPage = lazy(() =>
  import('./pages/admin/SellPage').then((module) => ({ default: module.SellPage })).catch(notLoaded),
)
const OrdersPage = lazy(() =>
  import('./pages/admin/OrdersPage').then((module) => ({ default: module.OrdersPage })).catch(notLoaded),
)
const ActivityPage = lazy(() =>
  import('./pages/admin/ActivityPage').then((module) => ({ default: module.ActivityPage })).catch(notLoaded),
)
const EmailsPage = lazy(() =>
  import('./pages/admin/EmailsPage').then((module) => ({ default: module.EmailsPage })).catch(notLoaded),
)
const TariffsPage = lazy(() =>
  import('./pages/admin/TariffsPage').then((module) => ({ default: module.TariffsPage })).catch(notLoaded),
)
const CouponsPage = lazy(() =>
  import('./pages/admin/CouponsPage').then((module) => ({ default: module.CouponsPage })).catch(notLoaded),
)
const UsersPage = lazy(() =>
  import('./pages/admin/UsersPage').then((module) => ({ default: module.UsersPage })).catch(notLoaded),
)
const TicketsPage = lazy(() =>
  import('./pages/TicketsPage').then((module) => ({ default: module.TicketsPage })).catch(notLoaded),
)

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
