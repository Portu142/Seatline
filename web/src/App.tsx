import { lazy, Suspense } from 'react'
import { Navigate, Route, Routes } from 'react-router'
import { RequireAuth } from './auth/RequireAuth'
import { Layout } from './components/Layout'
import { AccountPage } from './pages/AccountPage'
import { HomePage } from './pages/HomePage'
import { LoginPage } from './pages/LoginPage'
import { NotFoundPage } from './pages/NotFoundPage'
import { OrderPage } from './pages/OrderPage'
import { SimulatedPaymentPage } from './pages/SimulatedPaymentPage'
import { AdminLayout } from './pages/admin/AdminLayout'
import { MoviesPage } from './pages/admin/MoviesPage'
import { OccupancyPage } from './pages/admin/OccupancyPage'
import { SalesPage } from './pages/admin/SalesPage'
import { ScreeningsPage } from './pages/admin/ScreeningsPage'

// The screening page carries the SignalR client; loading it on demand keeps the first page light.
const ScreeningPage = lazy(() => import('./pages/ScreeningPage').then((module) => ({ default: module.ScreeningPage })))
// The door page carries the SignalR client and, once the camera starts, a QR reader.
const DoorPage = lazy(() => import('./pages/DoorPage').then((module) => ({ default: module.DoorPage })))
const TicketsPage = lazy(() => import('./pages/TicketsPage').then((module) => ({ default: module.TicketsPage })))

export function App() {
  return (
    <Routes>
      <Route element={<Layout />}>
        <Route index element={<HomePage />} />
        <Route path="login" element={<LoginPage />} />
        <Route
          path="screenings/:id"
          element={
            <Suspense fallback={null}>
              <ScreeningPage />
            </Suspense>
          }
        />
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
            <RequireAuth roles={['validator', 'admin']}>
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
              <AdminLayout />
            </RequireAuth>
          }
        >
          <Route index element={<Navigate to="movies" replace />} />
          <Route path="movies" element={<MoviesPage />} />
          <Route path="screenings" element={<ScreeningsPage />} />
          <Route path="occupancy" element={<OccupancyPage />} />
          <Route path="sales" element={<SalesPage />} />
        </Route>
        <Route path="*" element={<NotFoundPage />} />
      </Route>
    </Routes>
  )
}
