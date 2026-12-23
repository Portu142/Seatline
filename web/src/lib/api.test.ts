import { afterEach, beforeEach, describe, expect, test, vi } from 'vitest'
import { apiFetch, currentAccessToken, refreshSession, tokens, type AuthResponse } from './api'

function memoryStorage(): Storage {
  const items = new Map<string, string>()
  return {
    get length() {
      return items.size
    },
    clear: () => items.clear(),
    getItem: (key) => items.get(key) ?? null,
    key: (index) => [...items.keys()][index] ?? null,
    removeItem: (key) => void items.delete(key),
    setItem: (key, value) => void items.set(key, value),
  }
}

/** A session whose access token is already past its expiry margin, so `currentAccessToken` wants a refresh. */
const staleSession: AuthResponse = {
  accessToken: 'stale-access',
  accessTokenExpiresAt: new Date(Date.now() - 1_000).toISOString(),
  refreshToken: 'refresh-1',
  refreshTokenExpiresAt: new Date(Date.now() + 86_400_000).toISOString(),
  user: { id: 'u', email: 'v@x.dev', displayName: 'V', roles: ['validator'] },
}

describe('refreshSession', () => {
  const sessionChanges: (AuthResponse | null)[] = []

  beforeEach(() => {
    vi.stubGlobal('localStorage', memoryStorage())
    sessionChanges.length = 0
    tokens.subscribe((session) => sessionChanges.push(session))
    tokens.store(staleSession)
  })

  afterEach(() => {
    vi.unstubAllGlobals()
  })

  test('a network failure keeps the session (no sign-out) and the stale token is still handed out', async () => {
    vi.stubGlobal('fetch', vi.fn().mockRejectedValue(new TypeError('Failed to fetch')))

    expect(await refreshSession()).toBeNull()
    expect(tokens.refreshToken).toBe('refresh-1')
    expect(sessionChanges).toEqual([])
    expect(await currentAccessToken()).toBe('stale-access')
  })

  test('a server error keeps the session too', async () => {
    vi.stubGlobal('fetch', vi.fn().mockResolvedValue(new Response(null, { status: 503 })))

    expect(await refreshSession()).toBeNull()
    expect(tokens.refreshToken).toBe('refresh-1')
    expect(sessionChanges).toEqual([])
  })

  test('a rejected refresh token (401) signs out', async () => {
    vi.stubGlobal('fetch', vi.fn().mockResolvedValue(new Response(null, { status: 401 })))

    expect(await refreshSession()).toBeNull()
    expect(tokens.refreshToken).toBeNull()
    expect(sessionChanges).toEqual([null])
    expect(await currentAccessToken()).toBeNull()
  })

  test('a request answered 401 whose refresh is also rejected signs out (role changed or account turned off)', async () => {
    vi.stubGlobal(
      'fetch',
      vi.fn().mockImplementation(async () => new Response(null, { status: 401 })),
    )

    await expect(apiFetch('/api/admin/users')).rejects.toMatchObject({ status: 401 })
    expect(tokens.refreshToken).toBeNull()
    expect(sessionChanges).toEqual([null])
  })
})
