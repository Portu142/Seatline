// @vitest-environment jsdom
import { act } from 'react'
import { MemoryRouter, Route, Routes } from 'react-router'
import { afterEach, beforeEach, describe, expect, test, vi } from 'vitest'
import { AuthProvider } from '../../auth/AuthContext'
import { RequireAuth } from '../../auth/RequireAuth'
import { useAuth } from '../../auth/useAuth'
import { tokens, type AuthResponse } from '../../lib/api'
import type { AdminHall } from '../../lib/halls'
import { LoginPage } from '../LoginPage'
import { button, click, field, mountAdmin, setValue } from './adminTestKit'
import { HallEditorPage } from './HallEditorPage'

const hall: AdminHall = {
  id: 'h4',
  name: 'Hall 4',
  plan: ['SSS', 'SSS'],
  capacity: 6,
  active: true,
  upcomingScreenings: 0,
  planLocked: false,
}
const RECOVERED = 'Your unsaved drawing was recovered.'

const session = (id: string): AuthResponse => ({
  accessToken: `token-${id}`,
  accessTokenExpiresAt: '2099-01-01T00:00:00Z',
  refreshToken: `refresh-${id}`,
  refreshTokenExpiresAt: '2099-01-01T00:00:00Z',
  user: { id, email: `${id}@seatline.dev`, displayName: id, roles: ['admin'] },
})
const answer = (status: number, body: unknown) =>
  new Response(JSON.stringify(body), { status, headers: { 'Content-Type': 'application/json' } })

let kit: ReturnType<typeof mountAdmin>
let expired: boolean
let now: AdminHall
beforeEach(() => {
  sessionStorage.clear()
  localStorage.clear()
  tokens.store(session('ana'))
  expired = false
  now = hall
  vi.spyOn(console, 'error').mockImplementation(() => {})
  vi.stubGlobal('fetch', async (url: string, init: RequestInit = {}) => {
    const path = new URL(url).pathname
    if (path === '/api/auth/login') {
      expired = false
      return answer(200, session((JSON.parse(init.body as string) as { email: string }).email.split('@')[0]))
    }
    if (path === '/api/auth/logout') return new Response(null, { status: 204 })
    if (expired) return answer(401, { title: 'Unauthorized' })
    if (path === '/api/auth/refresh') return answer(200, session(tokens.refreshToken!.replace('refresh-', '')))
    return answer(200, path.endsWith('/auditoriums') && !init.method ? [now] : now)
  })
  kit = mountAdmin()
})
afterEach(() => {
  kit.unmount()
  tokens.clear()
  vi.unstubAllGlobals()
  vi.restoreAllMocks()
})

async function settle() {
  // Each answer starts the next request: the session, the hall, the list.
  for (let i = 0; i < 8; i++) await act(() => new Promise<void>((resolve) => setTimeout(resolve, 5)))
}
const text = () => kit.container.textContent ?? ''
const cellAt = (line: number, column: number) =>
  kit.container.querySelector(`[data-line="${line}"][data-column="${column}"]`)
const isEmpty = (line: number, column: number) => !!cellAt(line, column)?.getAttribute('aria-label')?.endsWith('empty')
const empty = async (line: number, column: number) => {
  await click(field(kit.container, 'Empty'))
  act(() => void cellAt(line, column)!.dispatchEvent(new MouseEvent('click', { bubbles: true })))
}

function SignOut() {
  const { logout } = useAuth()
  return (
    <button type="button" onClick={() => void logout()}>
      Sign out
    </button>
  )
}
async function open(address: string) {
  const editor = (
    <RequireAuth roles={['admin']}>
      <HallEditorPage />
    </RequireAuth>
  )
  kit.render(
    <MemoryRouter initialEntries={[address]}>
      <AuthProvider>
        <SignOut />
        <Routes>
          <Route path="/login" element={<LoginPage />} />
          <Route path="/admin/halls" element={<p>The list</p>} />
          <Route path="/admin/halls/new" element={editor} />
          <Route path="/admin/halls/:id" element={editor} />
        </Routes>
      </AuthProvider>
    </MemoryRouter>,
  )
  await settle()
}
async function signIn(id: string) {
  setValue(field(kit.container, 'Email'), `${id}@seatline.dev`)
  setValue(field(kit.container, 'Password'), 'x')
  await click(kit.container.querySelector<HTMLButtonElement>('button[type="submit"]')!)
  await settle()
}
async function saveWithoutSession(name: string) {
  expired = true
  await click(button(kit.container, name))
  await settle()
  expect(cellAt(0, 0)).toBeNull()
  expect(kit.container.querySelector('#password')).not.toBeNull()
}

describe('a session that ends', () => {
  test('on Save: the same person finds the name and the drawing again, and can save them', async () => {
    await open('/admin/halls/h4')
    await empty(1, 1)
    setValue(field(kit.container, 'Name'), 'Dorada')
    await saveWithoutSession('Save changes')
    await signIn('ana')
    expect(text()).toContain(RECOVERED)
    expect(isEmpty(1, 1)).toBe(true)
    expect(field(kit.container, 'Name').value).toBe('Dorada')
    const event = new Event('beforeunload', { cancelable: true })
    window.dispatchEvent(event)
    expect(event.defaultPrevented).toBe(true)

    await click(button(kit.container, 'Save changes'))
    await settle()
    expect(text()).toContain('The list')
    expect(sessionStorage).toHaveLength(0)
  })

  test('in a copy: comes back to the copy, not to an empty new hall', async () => {
    await open('/admin/halls/new?from=h4')
    await empty(0, 2)
    await saveWithoutSession('Add hall')
    await signIn('ana')
    expect(text()).toContain(RECOVERED)
    expect(cellAt(2, 0)).toBeNull()
    expect(isEmpty(0, 2)).toBe(true)
    expect(field(kit.container, 'Name').value).toBe('Hall 1')

    await click(button(kit.container, 'Discard it'))
    await settle()
    expect(isEmpty(0, 2)).toBe(false)
    expect(cellAt(1, 2)).not.toBeNull()
    expect(cellAt(2, 0)).toBeNull()
  })

  test('another person signing in does not see it, and it waits for its owner', async () => {
    await open('/admin/halls/h4')
    await empty(1, 1)
    await saveWithoutSession('Save changes')
    await signIn('eva')
    expect(isEmpty(1, 1)).toBe(false)
    expect(text()).not.toContain(RECOVERED)
    await click(button(kit.container, 'Sign out'))
    await settle()
    await signIn('ana')
    expect(isEmpty(1, 1)).toBe(true)
  })

  test('by hand asks nothing and keeps the draft too', async () => {
    const confirm = vi.spyOn(window, 'confirm')
    await open('/admin/halls/new')
    await empty(0, 0)
    await click(button(kit.container, 'Sign out'))
    await settle()
    expect(confirm).not.toHaveBeenCalled()
    await signIn('ana')
    expect(text()).toContain(RECOVERED)
    expect(isEmpty(0, 0)).toBe(true)
  })

  test('and a hall that got a screening meanwhile: Duplicate takes the drawing', async () => {
    await open('/admin/halls/h4')
    await empty(1, 1)
    await saveWithoutSession('Save changes')
    now = { ...hall, planLocked: true, upcomingScreenings: 1 }
    // The test client never reads twice what it has; the app does.
    kit.client.clear()
    await signIn('ana')
    expect(isEmpty(1, 1)).toBe(true)
    expect(text()).toContain('Duplicate it to keep your drawing in a new hall.')
    await click(kit.container.querySelector<HTMLElement>('a[href="/admin/halls/new?from=h4"]')!)
    await settle()
    expect(text()).toContain('New hall')
    expect(text()).not.toContain(RECOVERED)
    expect(isEmpty(1, 1)).toBe(true)
    // It moved: the hall it came from does not offer it again.
    expect(Object.keys(sessionStorage)).toEqual(['seatline.hallDraft.ana:/admin/halls/new?from=h4'])
  })
})
