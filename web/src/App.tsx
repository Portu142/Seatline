import { lazy, Suspense } from 'react'
import { Navigate, Route, Routes } from 'react-router'
import { RequireAuth } from './auth/RequireAuth'
import { Layout } from './components/Layout'
import { AccountPage } from './pages/AccountPage'
import { HomePage } from './pages/HomePage'
import { LoginPage } from './pages/LoginPage'
import { NotFoundPage } from './pages/NotFoundPage'
import { AdminLayout } from './pages/admin/AdminLayout'
import { MoviesPage } from './pages/admin/MoviesPage'
import { ScreeningsPage } from './pages/admin/ScreeningsPage'

// The screening page carries the SignalR client; loading it on demand keeps the first page light.
const ScreeningPage = lazy(() => import('./pages/ScreeningPage').then((module) => ({ default: module.ScreeningPage })))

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
          path="account"
          element={
            <RequireAuth>
              <AccountPage />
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
        </Route>
        <Route path="*" element={<NotFoundPage />} />
      </Route>
    </Routes>
  )
}
