// @vitest-environment jsdom
import { act, useEffect } from 'react'
import { MemoryRouter, Route, Routes, useNavigate } from 'react-router'
import { afterEach, beforeEach, expect, test, vi } from 'vitest'
import { t } from '../i18n'
import type { AuthResponse, Role } from '../lib/api'
import { button, click, mountAdmin, until } from '../pages/admin/adminTestKit'
import { AuthProvider } from './AuthContext'
import { DOOR_ROLES } from './doorStaff'
import { RequireAuth } from './RequireAuth'
import { useAuth } from './useAuth'

const STAFF_KEY = 'seatline.doorStaff'
const TOKEN_KEY = 'seatline.refreshToken'
const HOUR = 3_600_000
/** A promise answered from outside. */
function deferred<T>() {
  let resolve!: (value: T) => void
  const promise = new Promise<T>((done) => (resolve = done))
  return { promise, resolve }
}

const later = (ms: number) => new Date(Date.now() + ms).toISOString()

let kit: ReturnType<typeof mountAdmin>
let fetched: ReturnType<typeof vi.fn>

const session = (roles: Role[] = ['validator']): AuthResponse => ({
  accessToken: 'access',
  accessTokenExpiresAt: later(HOUR / 4),
  refreshToken: 'new',
  refreshTokenExpiresAt: later(24 * HOUR),
  user: { id: 'sara-id', email: 'sara@seatline.dev', displayName: 'Sara', roles },
})
const answer = (status: number, body: unknown = {}) => new Response(JSON.stringify(body), { status })
const remember = (until = later(HOUR)) =>
  localStorage.setItem(STAFF_KEY, JSON.stringify({ id: 'sara-id', name: 'Sara', roles: ['validator'], until }))
const remembered = () => localStorage.getItem(STAFF_KEY)
const cut = () => Promise.reject(new TypeError('Failed to fetch'))

let auth: ReturnType<typeof useAuth>
let goTo: ReturnType<typeof useNavigate>
/** What the pages see, also while none is shown. */
const Probe = () => {
  const seen = useAuth()
  const navigate = useNavigate()
  useEffect(() => {
    auth = seen
    goTo = navigate
  })
  return null
}
const Person = ({ page }: { page: string }) => `${page} of ${useAuth().user?.displayName}`
const open = (path: string) => {
  window.history.replaceState(null, '', path)
  kit.render(
    <AuthProvider>
      <MemoryRouter initialEntries={[path]}>
        <Probe />
        <Routes>
          <Route path="login" element="login" />
          <Route
            path="door"
            element={
              <RequireAuth roles={DOOR_ROLES} offline>
                <Person page="door" />
              </RequireAuth>
            }
          />
          <Route
            path="tickets"
            element={
              <RequireAuth>
                <Person page="tickets" />
              </RequireAuth>
            }
          />
        </Routes>
      </MemoryRouter>
    </AuthProvider>,
  )
}
const text = () => kit.container.textContent

beforeEach(() => {
  localStorage.clear()
  localStorage.setItem(TOKEN_KEY, 'old')
  fetched = vi.fn(cut)
  vi.stubGlobal('fetch', fetched)
  kit = mountAdmin()
})
afterEach(async () => {
  kit.unmount()
  // A renewal left open would be shared with the next test.
  localStorage.clear()
  window.history.replaceState(null, '', '/')
  vi.useRealTimers()
  vi.restoreAllMocks()
  vi.unstubAllGlobals()
})

test('without an answer the door opens as the person this phone remembers', async () => {
  remember()
  open('/door')
  await until(() => expect(text()).toBe('door of Sara'))
  expect(auth.status).toBe('offline')
  await act(async () => goTo('/tickets'))
  expect(text()).toContain(t.connection.title)
  await act(async () => goTo('/door'))
  expect(text()).toBe('door of Sara')
  expect(localStorage.getItem(TOKEN_KEY)).toBe('old')
})

test('the browser knows that it is offline: the door does not wait, and the late answer is used', async () => {
  remember()
  vi.spyOn(navigator, 'onLine', 'get').mockReturnValue(false)
  const late = deferred<Response>()
  fetched.mockImplementation(() => late.promise)
  open('/door')
  await until(() => expect(text()).toBe('door of Sara'))
  late.resolve(answer(200, session()))
  await until(() => expect(auth.status).toBe('authenticated'))
  expect(auth.user?.email).toBe('sara@seatline.dev')
  expect(localStorage.getItem(TOKEN_KEY)).toBe('new')
})

/** The renewal hangs, and the time that the door waits for it is under control. */
const hang = () => {
  remember()
  vi.useFakeTimers({ toFake: ['setTimeout', 'clearTimeout'] })
  vi.spyOn(AbortSignal, 'timeout').mockImplementation((ms) => {
    const controller = new AbortController()
    setTimeout(() => controller.abort(new DOMException('', 'TimeoutError')), ms)
    return controller.signal
  })
  const late = deferred<Response>()
  fetched.mockImplementation(async (url: string) => (url.endsWith('/refresh') ? late.promise : answer(200, session())))
  open('/door')
  return late
}
const pass = (ms: number) => act(() => vi.advanceTimersByTimeAsync(ms))

test('a network that hangs is waited for 15 seconds, and a refusal that comes later signs out', async () => {
  const late = hang()
  await pass(14_900)
  expect(text()).toBe(t.auth.restoring)
  await pass(200)
  expect(text()).toBe('door of Sara')
  vi.useRealTimers()
  late.resolve(answer(401))
  await until(() => expect(text()).toBe('login'))
  expect(remembered()).toBeNull()
})

test('somebody who signs in while the renewal hangs stays signed in', async () => {
  const late = hang()
  await act(async () => void (await auth.login('sara@seatline.dev', 'x')))
  await pass(15_100)
  expect(auth.status).toBe('authenticated')
  vi.useRealTimers()
  late.resolve(answer(200, session()))
  await act(async () => {})
})

test('nobody is remembered past the end of their session, nor without having been here', async () => {
  remember(later(-1))
  open('/door')
  await until(() => expect(text()).toContain(t.connection.title))
  expect(remembered()).toBeNull()
})

test('another page says that it needs a connection, and opens when there is one', async () => {
  remember()
  open('/tickets')
  await until(() => expect(text()).toContain(t.connection.title))
  expect(auth).toMatchObject({ status: 'offline', user: null })
  expect(text()).toContain(t.connection.noAnswer)
  vi.spyOn(navigator, 'onLine', 'get').mockReturnValue(false)
  act(() => void window.dispatchEvent(new Event('offline')))
  expect(text()).toContain(t.connection.check)
  expect(text()).not.toContain(t.connection.noAnswer)
  fetched.mockImplementation(async () => answer(200, session(['customer'])))
  await click(button(kit.container, t.errors.retry))
  await until(() => expect(text()).toBe('tickets of Sara'))
})

test('only door staff are remembered, without any token', async () => {
  fetched.mockImplementation(async () => answer(200, session()))
  open('/tickets')
  await until(() => expect(text()).toBe('tickets of Sara'))
  const kept = JSON.parse(remembered()!) as Record<string, unknown>
  expect(Object.keys(kept).toSorted()).toEqual(['id', 'name', 'roles', 'until'])
  expect(kept).toMatchObject({ id: 'sara-id', name: 'Sara', roles: ['validator'] })
  kit.unmount()
  kit = mountAdmin()
  fetched.mockImplementation(async () => answer(200, session(['customer'])))
  open('/tickets')
  await until(() => expect(text()).toBe('tickets of Sara'))
  expect(remembered()).toBeNull()
})

test('signing out and a refusal at start forget the person', async () => {
  remember()
  open('/door')
  await until(() => expect(text()).toBe('door of Sara'))
  await act(() => auth.logout())
  await until(() => expect(text()).toBe('login'))
  expect(remembered()).toBeNull()

  kit.unmount()
  kit = mountAdmin()
  remember()
  localStorage.setItem(TOKEN_KEY, 'old')
  fetched.mockImplementation(async () => answer(401))
  open('/door')
  await until(() => expect(text()).toBe('login'))
  expect(remembered()).toBeNull()
})

test('a session that is refused for another reason is as before, whoever is remembered', async () => {
  remember()
  fetched.mockImplementation(async () => answer(429))
  open('/door')
  await until(() => expect(text()).toBe('login'))
  expect(localStorage.getItem(TOKEN_KEY)).toBe('old')
})

const NOT_SESSIONS: [string, () => void][] = [
  ['another tab signed out', () => localStorage.removeItem(TOKEN_KEY)],
  ['there were too many tries', () => fetched.mockImplementation(async () => answer(429))],
  ['the server refuses the session', () => fetched.mockImplementation(async () => answer(401))],
]
for (const [what, change] of NOT_SESSIONS) {
  test(`trying again when ${what} goes to the sign-in`, async () => {
    open('/tickets')
    await until(() => expect(text()).toContain(t.connection.title))
    change()
    await click(button(kit.container, t.errors.retry))
    await until(() => expect(text()).toBe('login'))
  })
}

test('trying again without an answer stays, and can be tried again', async () => {
  open('/tickets')
  await until(() => expect(text()).toContain(t.connection.title))
  await click(button(kit.container, t.errors.retry))
  await until(() => expect(button(kit.container, t.errors.retry).disabled).toBe(false))
  expect(fetched).toHaveBeenCalledTimes(2)
  expect(text()).toContain(t.connection.title)
})

test('the session of who has the door open without a connection ends: it closes within a minute', async () => {
  remember(later(90_000))
  open('/door')
  await until(() => expect(text()).toBe('door of Sara'))
  kit.unmount()
  kit = mountAdmin()
  vi.useFakeTimers({ toFake: ['Date', 'setInterval', 'clearInterval'] })
  open('/door')
  await until(() => expect(text()).toBe('door of Sara'))
  act(() => void vi.advanceTimersByTime(60_000))
  expect(text()).toBe('door of Sara')
  act(() => void vi.advanceTimersByTime(60_000))
  expect(text()).toContain(t.connection.title)
  expect(remembered()).toBeNull()
})
