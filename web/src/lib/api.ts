import { language } from '../i18n'

export const API_URL: string = import.meta.env.VITE_API_URL ?? 'http://localhost:8080'

export type Role = 'customer' | 'admin' | 'validator'

export interface User {
  id: string
  email: string
  displayName: string
  roles: Role[]
}

export interface AuthResponse {
  accessToken: string
  accessTokenExpiresAt: string
  refreshToken: string
  refreshTokenExpiresAt: string
  user: User
}

export class ApiError extends Error {
  readonly status: number
  /** The parsed problem-details body, when there was one (e.g. takenSeatIds on a hold conflict). */
  readonly body: Record<string, unknown> | null

  constructor(status: number, message: string, body: Record<string, unknown> | null = null) {
    super(message)
    this.status = status
    this.body = body
  }

  /** Seat ids the hold endpoint reported as already taken (409), or an empty list. */
  get takenSeatIds(): string[] {
    const ids = this.body?.takenSeatIds
    return Array.isArray(ids) ? ids.filter((id): id is string => typeof id === 'string') : []
  }
}

const REFRESH_KEY = 'seatline.refreshToken'

/**
 * Token storage. The short-lived access token lives only in memory; the refresh token is kept
 * in localStorage so a reload keeps you signed in. (Moving it to an httpOnly cookie is on the
 * hardening list once the API and web share a domain.)
 */
let accessToken: string | null = null
let accessTokenExpiresAt = 0
let refreshInFlight: Promise<AuthResponse | null> | null = null
let onSessionChange: (session: AuthResponse | null) => void = () => {}

export const tokens = {
  get refreshToken() {
    return localStorage.getItem(REFRESH_KEY)
  },
  store(session: AuthResponse) {
    accessToken = session.accessToken
    accessTokenExpiresAt = Date.parse(session.accessTokenExpiresAt)
    localStorage.setItem(REFRESH_KEY, session.refreshToken)
  },
  clear() {
    accessToken = null
    accessTokenExpiresAt = 0
    localStorage.removeItem(REFRESH_KEY)
  },
  subscribe(listener: (session: AuthResponse | null) => void) {
    onSessionChange = listener
  },
}

async function parseError(response: Response): Promise<ApiError> {
  let message = response.statusText || 'Request failed'
  let extensions: Record<string, unknown> | null = null
  try {
    const body = (await response.json()) as {
      title?: string
      detail?: string
      errors?: Record<string, string[] | undefined>
    }
    // A ValidationProblem has no detail, only a generic title; its first field error is more useful.
    const firstError = body.errors ? Object.values(body.errors).flat().find(Boolean) : undefined
    message = body.detail ?? firstError ?? body.title ?? message
    extensions = body
  } catch {
    // Body was not JSON (e.g. 429 from the rate limiter); keep the status text.
  }
  return new ApiError(response.status, message, extensions)
}

async function rawResponse(path: string, init: RequestInit = {}, token?: string | null): Promise<Response> {
  const headers = new Headers(init.headers)
  if (init.body !== undefined) headers.set('Content-Type', 'application/json')
  if (token) headers.set('Authorization', `Bearer ${token}`)
  // The API answers film titles and synopses in this language, so they match the rest of the page.
  headers.set('Accept-Language', language)

  const response = await fetch(`${API_URL}${path}`, { ...init, headers })
  if (!response.ok) throw await parseError(response)
  return response
}

async function rawRequest<T>(path: string, init: RequestInit = {}, token?: string | null): Promise<T> {
  const response = await rawResponse(path, init, token)
  if (response.status === 204) return undefined as T
  return (await response.json()) as T
}

/**
 * Exchanges the stored refresh token for a new pair. Concurrent callers share one request. Only a refresh token the API
 * rejects (400/401) signs out; a network failure or server error resolves `null` and keeps the session, so a flaky
 * connection (e.g. a hub reconnecting as a phone wakes up) never logs staff out.
 */
export function refreshSession(): Promise<AuthResponse | null> {
  const refreshToken = tokens.refreshToken
  if (!refreshToken) return Promise.resolve(null)

  refreshInFlight ??= rawRequest<AuthResponse>('/api/auth/refresh', {
    method: 'POST',
    body: JSON.stringify({ refreshToken }),
  })
    .then((session) => {
      tokens.store(session)
      onSessionChange(session)
      return session
    })
    .catch((error: unknown) => {
      if (error instanceof ApiError && (error.status === 400 || error.status === 401)) {
        tokens.clear()
        onSessionChange(null)
      }
      return null
    })
    .finally(() => {
      refreshInFlight = null
    })

  return refreshInFlight
}

/** Margin before expiry at which a long-lived connection asks for a fresh access token instead. */
const TOKEN_EXPIRY_MARGIN_MS = 30_000

/**
 * The access token to hand to a long-lived connection (SignalR asks on every negotiate and reconnect): the one in
 * memory while it is comfortably valid, otherwise a refreshed one; if the refresh couldn't reach the API, the stale one
 * (the server decides). `null` when signed out.
 */
export async function currentAccessToken(): Promise<string | null> {
  if (accessToken && accessTokenExpiresAt - Date.now() > TOKEN_EXPIRY_MARGIN_MS) return accessToken
  if (!tokens.refreshToken) return accessToken
  return (await refreshSession())?.accessToken ?? accessToken
}

/** Runs an authenticated request, retrying once with a refreshed access token on 401. */
async function withRefresh<T>(send: (token: string | null) => Promise<T>): Promise<T> {
  try {
    return await send(accessToken)
  } catch (error) {
    if (!(error instanceof ApiError) || error.status !== 401 || !tokens.refreshToken) throw error
    const session = await refreshSession()
    if (!session) throw error
    return send(session.accessToken)
  }
}

/** Authenticated JSON request: retries once with a refreshed access token on 401. */
export function apiFetch<T>(path: string, init: RequestInit = {}): Promise<T> {
  return withRefresh((token) => rawRequest<T>(path, init, token))
}

/** Authenticated GET of a text body (e.g. an SVG), with the same token refresh as `apiFetch`. */
export function apiFetchText(path: string): Promise<string> {
  return withRefresh(async (token) => (await rawResponse(path, {}, token)).text())
}

/** Authenticated GET of a binary body (e.g. a PDF), with the same token refresh as `apiFetch`. */
export function apiFetchBlob(path: string): Promise<Blob> {
  return withRefresh(async (token) => (await rawResponse(path, {}, token)).blob())
}

export const authApi = {
  login: (email: string, password: string) =>
    rawRequest<AuthResponse>('/api/auth/login', {
      method: 'POST',
      body: JSON.stringify({ email, password }),
    }),
  logout: (refreshToken: string) =>
    rawRequest<void>('/api/auth/logout', {
      method: 'POST',
      body: JSON.stringify({ refreshToken }),
    }),
  me: () => apiFetch<User>('/api/auth/me'),
}
