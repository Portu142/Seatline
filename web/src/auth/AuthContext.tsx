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
import { forgetMarkedList, forgetRefused } from '../lib/offlineDoor/phone'
import { timeLimit } from '../lib/timeLimit'
import { AuthContext, type AuthStatus } from './context'
import { forgetStaff, isDoorAddress, rememberedStaff, rememberStaff } from './doorStaff'

/** How often the end of the session is looked at while the door is open without a connection. */
const STAFF_TICK_MS = 60_000

export function AuthProvider({ children }: { children: ReactNode }) {
  const [{ status, user }, setAuth] = useState<{ status: AuthStatus; user: User | null }>({
    status: tokens.refreshToken ? 'loading' : 'anonymous',
    user: null,
  })

  const applySession = useCallback((session: AuthResponse | null) => {
    // Their role was taken away: the list is no longer theirs to have.
    if (session && rememberStaff(session)) void forgetRefused()
    setAuth({ status: session ? 'authenticated' : 'anonymous', user: session?.user ?? null })
  }, [])

  const restore = useCallback(async () => {
    // The door opens as the person this phone remembers when nobody answers. The renewal goes on, and what comes of it
    // arrives through the subscription.
    const staff = isDoorAddress(window.location.pathname) ? rememberedStaff() : null
    const patience = staff ? timeLimit(navigator.onLine ? DOOR_RENEWAL_WAIT_MS : 0) : undefined
    const { session, unanswered } = await renewSession(patience)
    if (!unanswered) return applySession(session)
    // Somebody may have signed in or out meanwhile.
    setAuth((now) =>
      now.status === 'loading' || now.status === 'offline' ? { status: 'offline', user: staff ?? now.user } : now,
    )
  }, [applySession])

  // The page where somebody signed out may have closed before it deleted their list.
  useEffect(() => void forgetMarkedList(), [])

  // Restore the session after a reload using the stored refresh token.
  useEffect(() => {
    tokens.subscribe((session) => {
      applySession(session)
      // Without a session it is that the server refused it: signing out does not come this way.
      if (session) return
      forgetStaff()
      void forgetRefused()
    })
    // oxlint-disable-next-line react/set-state-in-effect -- It sets the state when the server answers.
    if (tokens.refreshToken) void restore()
  }, [applySession, restore])

  const unanswered = status === 'offline' && user !== null
  useEffect(() => {
    if (!unanswered) return
    const timer = setInterval(() => {
      if (!rememberedStaff()) setAuth((now) => (now.status === 'offline' ? { ...now, user: null } : now))
    }, STAFF_TICK_MS)
    return () => clearInterval(timer)
  }, [unanswered])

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

  const value = useMemo(
    () => ({ status, user, login, logout, retry: restore, hasRole }),
    [status, user, login, logout, restore, hasRole],
  )

  return <AuthContext value={value}>{children}</AuthContext>
}
