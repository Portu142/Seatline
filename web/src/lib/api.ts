import { language } from '../i18n'
import { inTurnOrTake } from './locks'
import { timeLimit } from './timeLimit'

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
  /** On a 401: the session could not be renewed because the renewal got no answer, so nobody refused it. */
  renewalUnanswered = false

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

/**
 * True when the server did not answer: the request never arrived, its answer was lost or took longer than the time
 * limit of its signal, the server failed (5xx), or the session could not be renewed for one of those reasons. Any other
 * 4xx is an answer, and a request the page itself gave up is neither.
 */
export function isNoAnswer(error: unknown): boolean {
  if (error instanceof ApiError) return error.status >= 500 || error.renewalUnanswered
  if (error instanceof DOMException) return error.name === 'TimeoutError'
  // What `fetch` throws without a connection, and what comes of a body that is not the API's (a Wi-Fi sign-in page).
  return error instanceof TypeError || error instanceof SyntaxError
}

const REFRESH_KEY = 'seatline.refreshToken'

/**
 * Token storage. The short-lived access token lives only in memory; the refresh token is kept
 * in localStorage so a reload keeps you signed in. (Moving it to an httpOnly cookie is on the
 * hardening list once the API and web share a domain.)
 */
let accessToken: string | null = null
let accessTokenExpiresAt = 0
/** The session signed in or renewed by this tab. Another tab may have stored a newer refresh token since. */
let currentSession: AuthResponse | null = null
let renewalInFlight: Promise<Renewal> | null = null
let onSessionChange: (session: AuthResponse | null) => void = () => {}

export const tokens = {
  get refreshToken() {
    return localStorage.getItem(REFRESH_KEY)
  },
  store(session: AuthResponse) {
    currentSession = session
    accessToken = session.accessToken
    accessTokenExpiresAt = Date.parse(session.accessTokenExpiresAt)
    localStorage.setItem(REFRESH_KEY, session.refreshToken)
  },
  clear() {
    currentSession = null
    accessToken = null
    accessTokenExpiresAt = 0
    localStorage.removeItem(REFRESH_KEY)
  },
  subscribe(listener: (session: AuthResponse | null) => void) {
    onSessionChange = listener
  },
  /**
   * Tells when another tab signs in or renews its session (`true`), and when it signs out or is refused (`false`).
   * Returns how to stop listening.
   */
  onChangedElsewhere(listener: (signedIn: boolean) => void) {
    const onStorage = ({ key, newValue }: StorageEvent) => {
      // Without a key everything was cleared.
      if (key === REFRESH_KEY || key === null) listener(newValue !== null)
    }
    window.addEventListener('storage', onStorage)
    return () => window.removeEventListener('storage', onStorage)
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

/** How a renewal ended. Without a session, `unanswered` tells a renewal nobody answered from one that was refused. */
export interface Renewal {
  session: AuthResponse | null
  unanswered: boolean
}

/** How long the request of a renewal can take, for everybody: more than a sleeping server needs to start. */
export const RENEWAL_LIMIT_MS = 90_000

/** A tab that has been at a renewal for longer than its request can take is a suspended one. */
export const RENEWER_PATIENCE_MS = RENEWAL_LIMIT_MS + 5_000

/** How long the door waits for a renewal before it decides by itself. */
export const DOOR_RENEWAL_WAIT_MS = 15_000

/**
 * Exchanges the stored refresh token for a new pair. Concurrent callers share one request, and the tabs of a browser
 * renew one at a time, without waiting for one that was suspended in the middle. Only a refresh token the API rejects (400/401) signs out; a network failure or server error keeps
 * the session, so a flaky connection (e.g. a hub reconnecting as a phone wakes up) never logs staff out.
 *
 * A `patience` ends the wait of this caller, as a renewal without an answer. The renewal goes on, and so do the callers
 * without one, up to `RENEWAL_LIMIT_MS` for the request: a server that is starting can take a while, and nobody must look
 * signed out for it.
 */
export async function renewSession(patience?: AbortSignal): Promise<Renewal> {
  if (!tokens.refreshToken) return { session: null, unanswered: false }

  renewalInFlight ??= inTurnOrTake('seatline.renewal', renewStoredToken, RENEWER_PATIENCE_MS)
    // The browser refused to store the new session.
    .catch((): Renewal => ({ session: null, unanswered: false }))
    .finally(() => {
      renewalInFlight = null
    })
  const renewal = renewalInFlight
  return untilAborted(() => renewal, patience).catch((): Renewal => ({ session: null, unanswered: true }))
}

/** The session after renewing it (see `renewSession`), or `null` whatever the reason there is none. */
export async function refreshSession(): Promise<AuthResponse | null> {
  return (await renewSession()).session
}

/**
 * Renews the token stored now: another tab may have renewed it while this one waited its turn. If it changes again
 * before the answer, the answer is of a session that is no longer this browser's and is dropped.
 */
async function renewStoredToken(beat: () => void): Promise<Renewal> {
  for (;;) {
    beat()
    const refreshToken = tokens.refreshToken
    if (!refreshToken) return { session: null, unanswered: false }

    let session: AuthResponse | null = null
    let failure: unknown = null
    const limit = timeLimit(RENEWAL_LIMIT_MS)
    try {
      session = await rawRequest<AuthResponse>('/api/auth/refresh', {
        method: 'POST',
        body: JSON.stringify({ refreshToken }),
        signal: limit,
      })
    } catch (error) {
      failure = error
    }

    const stored = tokens.refreshToken
    if (stored !== refreshToken) {
      // Signed in here meanwhile. Otherwise go round: signed out, or a token of another tab that this one must renew.
      if (stored && currentSession?.refreshToken === stored) return { session: currentSession, unanswered: false }
      continue
    }
    if (session) {
      tokens.store(session)
      onSessionChange(session)
      return { session, unanswered: false }
    }
    if (failure instanceof ApiError && (failure.status === 400 || failure.status === 401)) {
      tokens.clear()
      onSessionChange(null)
    }
    // Some browsers fail with a plain AbortError instead of the reason of the signal.
    return { session: null, unanswered: limit.aborted || isNoAnswer(failure) }
  }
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

/** The outcome of `work`, or the reason of `signal` as soon as it aborts; `work` itself goes on. */
function untilAborted<T>(work: () => Promise<T>, signal?: AbortSignal | null): Promise<T> {
  if (!signal) return work()
  if (signal.aborted) return Promise.reject(signal.reason)
  return new Promise<T>((resolve, reject) => {
    const giveUp = () => reject(signal.reason)
    signal.addEventListener('abort', giveUp, { once: true })
    void work()
      .then(resolve, reject)
      .finally(() => signal.removeEventListener('abort', giveUp))
  })
}

/**
 * Runs an authenticated request, retrying once with a refreshed access token on 401. When there is none the 401 is
 * thrown, and it says whether that was for lack of an answer (see `isNoAnswer`). Only the door gives a `signal`: it has
 * its own list to decide with, so it does not wait for a renewal as long as the other pages do.
 */
async function withRefresh<T>(send: (token: string | null) => Promise<T>, signal?: AbortSignal | null): Promise<T> {
  try {
    return await send(accessToken)
  } catch (error) {
    if (!(error instanceof ApiError) || error.status !== 401 || !tokens.refreshToken) throw error
    const { session, unanswered } = await untilAborted(
      () => renewSession(signal ? timeLimit(DOOR_RENEWAL_WAIT_MS) : undefined),
      signal,
    )
    if (!session) {
      error.renewalUnanswered = unanswered
      throw error
    }
    return send(session.accessToken)
  }
}

/**
 * Authenticated JSON request: retries once with a refreshed access token on 401. A `signal` in `init` gives up the
 * request, and is rejected with its reason, but never the renewal: its answer may be on the way with the only token that
 * still works, so it goes on for the next request.
 */
export async function apiFetch<T>(path: string, init: RequestInit = {}): Promise<T> {
  try {
    return await withRefresh((token) => rawRequest<T>(path, init, token), init.signal)
  } catch (error) {
    // Some browsers fail with a plain AbortError whatever the reason of the signal.
    if (init.signal?.aborted && !(error instanceof ApiError)) throw init.signal.reason
    throw error
  }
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
