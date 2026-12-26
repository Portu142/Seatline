import { useCallback, useEffect, useMemo, useState, type ReactNode } from 'react'
import {
  authApi,
  DOOR_RENEWAL_WAIT_MS,
  renewSession,
  tokens,
  type AuthResponse,
  type Role,
  type User,
} from '../lib/api'
import { forgetRefused } from '../lib/offlineDoor/phone'
import { timeLimit } from '../lib/timeLimit'
import { AuthContext, type AuthStatus } from './context'
import { forgetStaff, isDoorAddress, rememberedStaff, rememberStaff } from './doorStaff'

export function AuthProvider({ children }: { children: ReactNode }) {
  const [{ status, user }, setAuth] = useState<{ status: AuthStatus; user: User | null }>({
    status: tokens.refreshToken ? 'loading' : 'anonymous',
    user: null,
  })

  const applySession = useCallback((session: AuthResponse | null) => {
    if (session) rememberStaff(session)
    setAuth({ status: session ? 'authenticated' : 'anonymous', user: session?.user ?? null })
  }, [])

  // Restore the session after a reload using the stored refresh token.
  useEffect(() => {
    tokens.subscribe((session) => {
      applySession(session)
      // Without a session it is that the server refused it: signing out does not come this way.
      if (session) return
      forgetStaff()
      void forgetRefused()
    })
    const restore = async () => {
      // The door opens as the person this phone remembers when nobody answers. The renewal goes on, and what comes of it
      // arrives through the subscription.
      const staff = isDoorAddress(window.location.pathname) ? rememberedStaff() : null
      const patience = staff ? timeLimit(navigator.onLine ? DOOR_RENEWAL_WAIT_MS : 0) : undefined
      const { session, unanswered } = await renewSession(patience)
      if (!unanswered) return applySession(session)
      // Somebody may have signed in meanwhile.
      setAuth((now) => (now.status === 'loading' ? { status: 'offline', user: staff } : now))
    }
    if (tokens.refreshToken) void restore()
  }, [applySession])

  const login = useCallback(
    async (email: string, password: string) => {
      const session = await authApi.login(email, password)
      tokens.store(session)
      applySession(session)
      return session.user
    },
    [applySession],
  )

  const logout = useCallback(async () => {
    const refreshToken = tokens.refreshToken
    tokens.clear()
    forgetStaff()
    applySession(null)
    if (refreshToken) await authApi.logout(refreshToken).catch(() => undefined)
  }, [applySession])

  const hasRole = useCallback((...roles: Role[]) => !!user && roles.some((r) => user.roles.includes(r)), [user])

  const value = useMemo(() => ({ status, user, login, logout, hasRole }), [status, user, login, logout, hasRole])

  return <AuthContext value={value}>{children}</AuthContext>
}
