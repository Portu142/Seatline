import { createContext } from 'react'
import type { Role, User } from '../lib/api'

/**
 * `offline` is that nobody answered whether the stored session is still good. On the door page `user` is then the person
 * this phone remembers, if any.
 */
export type AuthStatus = 'loading' | 'authenticated' | 'anonymous' | 'offline'

export interface AuthContextValue {
  status: AuthStatus
  user: User | null
  login: (email: string, password: string) => Promise<User>
  logout: () => Promise<void>
  /** Asks again about a session that nobody answered for. */
  retry: () => Promise<void>
  hasRole: (...roles: Role[]) => boolean
}

export const AuthContext = createContext<AuthContextValue | null>(null)
