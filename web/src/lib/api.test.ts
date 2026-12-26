import { afterEach, beforeEach, describe, expect, test, vi } from 'vitest'
import {
  ApiError,
  apiFetch,
  currentAccessToken,
  isNoAnswer,
  refreshSession,
  renewSession,
  tokens,
  type AuthResponse,
} from './api'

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

/** A pair as the API gives it, told apart by `n`. */
function pair(n: string): AuthResponse {
  return {
    ...staleSession,
    accessToken: `access-${n}`,
    accessTokenExpiresAt: new Date(Date.now() + 900_000).toISOString(),
    refreshToken: `refresh-${n}`,
  }
}

const json = (body: unknown, status = 200) => new Response(JSON.stringify(body), { status })
const timedOut = () => new DOMException('No answer in time.', 'TimeoutError')

interface Sent {
  path: string
  body: Record<string, unknown> | null
  token: string | null
  signal: AbortSignal | null
  answer: (response: Response) => void
  fail: (error: unknown) => void
}

/** A `fetch` whose requests wait until the test answers them, and which hangs up like the real one. */
function heldFetch() {
  const sent: Sent[] = []
  vi.stubGlobal('fetch', (url: string, init: RequestInit) => {
    let resolve!: (response: Response) => void
    let reject!: (error: unknown) => void
    const promise = new Promise<Response>((onAnswer, onFailure) => {
      resolve = onAnswer
      reject = onFailure
    })
    init.signal?.addEventListener('abort', () => reject(new DOMException('Aborted', 'AbortError')))
    sent.push({
      path: new URL(url).pathname,
      body: typeof init.body === 'string' ? (JSON.parse(init.body) as Record<string, unknown>) : null,
      token: new Headers(init.headers).get('Authorization'),
      signal: init.signal ?? null,
      answer: resolve,
      fail: reject,
    })
    return promise
  })
  const next = async (count: number) => {
    await vi.waitFor(() => expect(sent).toHaveLength(count))
    return sent[count - 1]
  }
  return { sent, next }
}

const quiet = () => new Promise((resolve) => setTimeout(resolve, 20))

describe('a renewal in flight when what is stored changes', () => {
  const sessionChanges: (AuthResponse | null)[] = []

  beforeEach(() => {
    vi.stubGlobal('localStorage', memoryStorage())
    sessionChanges.length = 0
    tokens.subscribe((session) => sessionChanges.push(session))
    tokens.store(staleSession)
  })
  afterEach(() => void vi.unstubAllGlobals())

  test('signing out meanwhile stays signed out', async () => {
    const { next } = heldFetch()
    const renewal = refreshSession()
    const request = await next(1)
    tokens.clear()
    request.answer(json(pair('2')))

    expect(await renewal).toBeNull()
    expect(tokens.refreshToken).toBeNull()
    expect(sessionChanges).toEqual([])
    expect(await currentAccessToken()).toBeNull()
  })

  test.each([
    ['its pair', () => json(pair('2'))],
    ['its refusal', () => json({}, 401)],
  ])(
    'another tab renewed meanwhile: %s does not touch the token that tab stored, which is renewed',
    async (_, answer) => {
      const { sent, next } = heldFetch()
      const renewal = refreshSession()
      const first = await next(1)
      localStorage.setItem('seatline.refreshToken', 'refresh-other')
      first.answer(answer())

      const second = await next(2)
      expect(second.body).toEqual({ refreshToken: 'refresh-other' })
      expect(tokens.refreshToken).toBe('refresh-other')
      expect(sessionChanges).toEqual([])
      second.answer(json(pair('3')))

      expect((await renewal)?.accessToken).toBe('access-3')
      expect(tokens.refreshToken).toBe('refresh-3')
      expect(sessionChanges.map((s) => s?.accessToken)).toEqual(['access-3'])
      expect(sent).toHaveLength(2)
    },
  )

  test('signing in meanwhile keeps the new session', async () => {
    const { sent, next } = heldFetch()
    const renewal = refreshSession()
    const request = await next(1)
    tokens.store(pair('login'))
    request.answer(json({}, 401))

    expect((await renewal)?.accessToken).toBe('access-login')
    expect(tokens.refreshToken).toBe('refresh-login')
    expect(sessionChanges).toEqual([])
    expect(sent).toHaveLength(1)
  })
})

describe('isNoAnswer', () => {
  test.each([
    ['a network failure', new TypeError('Failed to fetch'), true],
    ['a time limit', timedOut(), true],
    ['a body that is not JSON', new SyntaxError('Unexpected token <'), true],
    ['500', new ApiError(500, ''), true],
    ['503', new ApiError(503, ''), true],
    ['400', new ApiError(400, ''), false],
    ['401', new ApiError(401, ''), false],
    ['403', new ApiError(403, ''), false],
    ['404', new ApiError(404, ''), false],
    ['409', new ApiError(409, ''), false],
    ['429', new ApiError(429, ''), false],
    ['a request the page gave up', new DOMException('Aborted', 'AbortError'), false],
    ['any other failure', new Error('bug'), false],
    ['nothing', null, false],
  ])('%s', (_, error, expected) => {
    expect(isNoAnswer(error)).toBe(expected)
  })
})

describe('a 401 whose renewal fails', () => {
  beforeEach(() => {
    vi.stubGlobal('localStorage', memoryStorage())
    tokens.subscribe(() => {})
    tokens.store(staleSession)
  })
  afterEach(() => void vi.unstubAllGlobals())

  test.each([
    ['no connection', () => Promise.reject(new TypeError('Failed to fetch')), true, 'refresh-1'],
    ['a server error', async () => json({}, 503), true, 'refresh-1'],
    ['a refusal', async () => json({}, 401), false, null],
    ['too many renewals', async () => json({}, 429), false, 'refresh-1'],
  ])('%s: the same 401, and whether there was an answer', async (_, renewal, noAnswer, stored) => {
    vi.stubGlobal('fetch', (url: string) =>
      url.endsWith('/api/auth/refresh') ? renewal() : Promise.resolve(json({ title: 'Expired' }, 401)),
    )
    const error: unknown = await apiFetch('/api/x').catch((e: unknown) => e)
    expect(error).toBeInstanceOf(ApiError)
    expect(error).toMatchObject({ status: 401, message: 'Expired' })
    expect(isNoAnswer(error)).toBe(noAnswer)
    expect(tokens.refreshToken).toBe(stored)
  })
})

describe('apiFetch with a signal', () => {
  beforeEach(() => {
    vi.stubGlobal('localStorage', memoryStorage())
    tokens.subscribe(() => {})
    tokens.store(staleSession)
  })
  afterEach(() => void vi.unstubAllGlobals())

  test('gives up the request with the reason of the signal', async () => {
    const { next } = heldFetch()
    const limit = new AbortController()
    const result = apiFetch('/api/x', { signal: limit.signal }).catch((e: unknown) => e)
    await next(1)
    limit.abort(timedOut())
    expect(await result).toMatchObject({ name: 'TimeoutError' })
  })

  test('during a renewal it gives up at once, the renewal goes on and the request is not repeated', async () => {
    const { sent, next } = heldFetch()
    const limit = new AbortController()
    const result = apiFetch('/api/x', { signal: limit.signal }).catch((e: unknown) => e)
    ;(await next(1)).answer(json({}, 401))
    const renewal = await next(2)
    expect(renewal.path).toBe('/api/auth/refresh')
    limit.abort(timedOut())
    expect(renewal.signal?.aborted).toBe(false)
    expect(isNoAnswer(await result)).toBe(true)

    renewal.answer(json(pair('2')))
    await vi.waitFor(() => expect(tokens.refreshToken).toBe('refresh-2'))
    await quiet()
    expect(sent).toHaveLength(2)
  })

  test('without giving up, the request is repeated with the new token', async () => {
    const { next } = heldFetch()
    const result = apiFetch('/api/x', { signal: new AbortController().signal })
    ;(await next(1)).answer(json({}, 401))
    ;(await next(2)).answer(json(pair('2')))
    const again = await next(3)
    expect(again.token).toBe('Bearer access-2')
    again.answer(json({ ok: true }))
    expect(await result).toEqual({ ok: true })
  })
})

describe('two tabs', () => {
  type Tab = typeof import('./api')
  /** A tab: its own copy of the module, with the browser's storage and locks shared. */
  async function openTab(): Promise<Tab> {
    vi.resetModules()
    return import('./api')
  }

  beforeEach(() => {
    vi.stubGlobal('localStorage', memoryStorage())
    localStorage.setItem('seatline.refreshToken', 'refresh-1')
  })
  afterEach(() => void vi.unstubAllGlobals())

  test('renew one at a time, the second with the token the first one stored', async () => {
    const [one, two] = [await openTab(), await openTab()]
    const { sent, next } = heldFetch()
    const renewals = [one.refreshSession(), two.refreshSession()]
    const first = await next(1)
    await quiet()
    expect(sent).toHaveLength(1)
    first.answer(json(pair('2')))
    const second = await next(2)
    expect(second.body).toEqual({ refreshToken: 'refresh-2' })
    second.answer(json(pair('3')))
    expect((await Promise.all(renewals)).map((s) => s?.accessToken)).toEqual(['access-2', 'access-3'])
    expect(localStorage.getItem('seatline.refreshToken')).toBe('refresh-3')
  })

  test('the second one renews nothing when the first one signed out meanwhile', async () => {
    const [one, two] = [await openTab(), await openTab()]
    const { sent, next } = heldFetch()
    const renewals = [one.refreshSession(), two.refreshSession()]
    const first = await next(1)
    one.tokens.clear()
    first.answer(json(pair('2')))
    expect(await Promise.all(renewals)).toEqual([null, null])
    expect(sent).toHaveLength(1)
  })

  test('one that was suspended in the middle of a renewal long ago does not hold the other', async () => {
    const [one, two] = [await openTab(), await openTab()]
    const { next } = heldFetch()
    void one.refreshSession()
    await next(1)
    localStorage.setItem('seatline.renewal.since', String(Date.now() - 100_000))
    const renewal = two.refreshSession()
    ;(await next(2)).answer(json(pair('2')))
    expect((await renewal)?.accessToken).toBe('access-2')
  })

  test.each([
    ['without Web Locks', {}],
    ['when the browser refuses the lock', { locks: { request: () => Promise.reject(new Error('refused')) } }],
  ])('%s each one renews on its own, once', async (_, locks) => {
    vi.stubGlobal('navigator', { language: 'en', languages: ['en'], ...locks })
    const [one, two] = [await openTab(), await openTab()]
    const { sent, next } = heldFetch()
    const renewals = [one.refreshSession(), one.refreshSession(), two.refreshSession()]
    await next(2)
    expect(sent.map((request) => request.body)).toEqual([{ refreshToken: 'refresh-1' }, { refreshToken: 'refresh-1' }])
    for (const request of sent) request.answer(json({}, 503))
    expect(await Promise.all(renewals)).toEqual([null, null, null])
  })
})

describe('how long to wait for a renewal', () => {
  const sessionChanges: (AuthResponse | null)[] = []
  /** The wait of the door. `requestLimit` is the one of the request itself. */
  let limit: AbortController
  let requestLimit: AbortController
  beforeEach(() => {
    limit = new AbortController()
    requestLimit = new AbortController()
    vi.spyOn(AbortSignal, 'timeout').mockImplementation((ms) => (ms === 90_000 ? requestLimit : limit).signal)
    vi.stubGlobal('localStorage', memoryStorage())
    sessionChanges.length = 0
    tokens.subscribe((session) => sessionChanges.push(session))
    tokens.store(staleSession)
  })
  afterEach(() => {
    vi.restoreAllMocks()
    vi.unstubAllGlobals()
  })
  const kept = () => {
    expect(tokens.refreshToken).toBe('refresh-1')
    expect(sessionChanges).toEqual([])
  }

  test('the door and another page wait for the same one: the door gives up after 15 seconds, the page gets the session', async () => {
    const { sent, next } = heldFetch()
    const page = refreshSession()
    const door = renewSession(limit.signal)
    const request = await next(1)
    limit.abort(timedOut())
    expect(await door).toEqual({ session: null, unanswered: true })
    kept()
    expect(request.signal?.aborted).toBe(false)

    request.answer(json(pair('2')))
    expect((await page)?.accessToken).toBe('access-2')
    expect(tokens.refreshToken).toBe('refresh-2')
    expect(sessionChanges.map((session) => session?.accessToken)).toEqual(['access-2'])
    expect(sent).toHaveLength(1)
  })

  test('a request of the door waits 15 seconds for it, and then there was no answer; the next one uses it', async () => {
    const { sent, next } = heldFetch()
    const own = new AbortController()
    const result = apiFetch('/api/door/x', { signal: own.signal }).catch((error: unknown) => error)
    ;(await next(1)).answer(json({}, 401))
    const renewal = await next(2)
    expect(vi.mocked(AbortSignal.timeout).mock.calls).toEqual([[15_000], [90_000]])
    limit.abort(timedOut())
    const failure = await result
    expect(failure).toMatchObject({ status: 401 })
    expect(isNoAnswer(failure)).toBe(true)

    renewal.answer(json(pair('2')))
    await vi.waitFor(() => expect(tokens.refreshToken).toBe('refresh-2'))
    void apiFetch('/api/door/x', { signal: own.signal })
    expect((await next(3)).token).toBe('Bearer access-2')
    expect(sent).toHaveLength(3)
  })

  test('a request of another page waits for as long as the renewal takes', async () => {
    const { next } = heldFetch()
    const result = apiFetch('/api/x')
    ;(await next(1)).answer(json({}, 401))
    const renewal = await next(2)
    expect(vi.mocked(AbortSignal.timeout).mock.calls).toEqual([[90_000]])
    renewal.answer(json(pair('2')))
    ;(await next(3)).answer(json({ ok: true }))
    expect(await result).toEqual({ ok: true })
  })

  test('the wait for a tab that holds the turn counts for the door, and the renewal takes its turn when it comes', async () => {
    let release!: () => void
    const holder = navigator.locks.request(
      'seatline.renewal',
      () => new Promise<void>((resolve) => (release = resolve)),
    )
    await vi.waitFor(() => expect(release).toBeDefined())
    const { sent, next } = heldFetch()
    const door = renewSession(limit.signal)
    await quiet()
    limit.abort(timedOut())
    expect(await door).toEqual({ session: null, unanswered: true })
    expect(sent).toHaveLength(0)
    // The limit of the request does not count the wait for the turn.
    expect(AbortSignal.timeout).not.toHaveBeenCalled()
    release()
    await holder
    ;(await next(1)).answer(json(pair('2')))
    await vi.waitFor(() => expect(tokens.refreshToken).toBe('refresh-2'))
  })

  // heldFetch fails with a plain AbortError, like the browsers that do not give the reason of the signal.
  test('a request that hangs is given up after 90 seconds, by everybody, and the next one asks again', async () => {
    const { next } = heldFetch()
    const page = renewSession()
    const door = renewSession(limit.signal)
    await next(1)
    requestLimit.abort(timedOut())
    expect(await page).toEqual({ session: null, unanswered: true })
    expect(await door).toEqual({ session: null, unanswered: true })
    kept()

    requestLimit = new AbortController()
    const again = renewSession()
    ;(await next(2)).answer(json(pair('2')))
    expect((await again).session?.accessToken).toBe('access-2')
  })

  test('a new session that the browser refuses to store is no session, not a failure', async () => {
    vi.stubGlobal('fetch', async () => json(pair('2')))
    vi.spyOn(localStorage, 'setItem').mockImplementation(() => {
      throw new DOMException('full', 'QuotaExceededError')
    })
    expect(await refreshSession()).toBeNull()
    kept()
  })
})
