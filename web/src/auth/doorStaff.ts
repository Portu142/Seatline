import type { AuthResponse, Role, User } from '../lib/api'

/** The roles that can work at the door. */
export const DOOR_ROLES: Role[] = ['validator', 'admin']

const STAFF_KEY = 'seatline.doorStaff'

/** Who can open the door on this phone without a connection. It has no token, so it opens nothing on the server. */
interface DoorStaff {
  id: string
  name: string
  roles: Role[]
  /** When their session ends. */
  until: string
}

/** The door page, the only one that opens without a connection. */
export const isDoorAddress = (pathname: string) => /^\/door\/?$/i.test(pathname)

/**
 * Remembers the person of this session if they work at the door, and forgets whoever was there before. Returns whether
 * the phone was of somebody at the door and no longer is.
 */
export function rememberStaff({ user, refreshTokenExpiresAt }: AuthResponse): boolean {
  if (!user.roles.some((role) => DOOR_ROLES.includes(role))) {
    const lost = localStorage.getItem(STAFF_KEY) !== null
    forgetStaff()
    return lost
  }
  const staff: DoorStaff = { id: user.id, name: user.displayName, roles: user.roles, until: refreshTokenExpiresAt }
  try {
    localStorage.setItem(STAFF_KEY, JSON.stringify(staff))
  } catch {
    // Without space the door still works, but does not open without a connection.
  }
  return false
}

export function forgetStaff() {
  localStorage.removeItem(STAFF_KEY)
}

/** Who is remembered, while their session would still be valid. Their email is not kept. */
export function rememberedStaff(): User | null {
  try {
    const { id, name, roles, until } = JSON.parse(localStorage.getItem(STAFF_KEY) ?? '') as DoorStaff
    if (Date.parse(until) > Date.now()) return { id, email: '', displayName: name, roles }
  } catch {
    // Nobody, or something that this page did not write.
  }
  forgetStaff()
  return null
}
