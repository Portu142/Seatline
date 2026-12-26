// @vitest-environment jsdom
import { act } from 'react'
import { MemoryRouter } from 'react-router'
import { afterEach, beforeEach, expect, test, vi } from 'vitest'
import { AuthContext } from '../auth/context'
import { t } from '../i18n'
import { button, mountAdmin, until } from '../pages/admin/adminTestKit'
import { Layout } from './Layout'

vi.mock('../lib/offlineDoor/thisPhone', () => {
  throw new Error('The connection was lost before it was loaded.')
})

let kit: ReturnType<typeof mountAdmin>
beforeEach(() => {
  kit = mountAdmin()
})
afterEach(() => {
  kit.unmount()
  vi.restoreAllMocks()
})

test('staff can sign out although the code of the door cannot be loaded', async () => {
  const logout = vi.fn(async () => {})
  const user = { id: 'sara-id', email: 'sara@seatline.dev', displayName: 'Sara', roles: ['validator' as const] }
  const auth = {
    status: 'authenticated' as const,
    user,
    login: async () => user,
    logout,
    retry: async () => {},
    hasRole: () => true,
  }
  kit.render(
    <AuthContext value={auth}>
      <MemoryRouter>
        <Layout />
      </MemoryRouter>
    </AuthContext>,
  )
  act(() => button(kit.container, t.layout.signOut).click())
  await until(() => expect(logout).toHaveBeenCalledTimes(1))
  expect(kit.container.querySelector('dialog')).toBeNull()
})

const nobody = {
  status: 'anonymous' as const,
  user: null,
  login: () => Promise.reject(new Error('not here')),
  logout: async () => {},
  retry: async () => {},
  hasRole: () => false,
}
const noticeAt = (path: string) => {
  kit.render(
    <AuthContext value={nobody}>
      <MemoryRouter key={path} initialEntries={[path]}>
        <Layout />
      </MemoryRouter>
    </AuthContext>,
  )
  return kit.container.querySelector('main [role=status]')?.textContent
}

test('without a connection every page but the door says that it needs one, until it returns', () => {
  const onLine = vi.spyOn(navigator, 'onLine', 'get').mockReturnValue(false)
  expect(noticeAt('/door')).toBe('')
  expect(noticeAt('/tickets')).toBe(t.connection.offline)
  onLine.mockReturnValue(true)
  act(() => void window.dispatchEvent(new Event('online')))
  expect(kit.container.textContent).not.toContain(t.connection.offline)
  onLine.mockReturnValue(false)
  act(() => void window.dispatchEvent(new Event('offline')))
  expect(kit.container.textContent).toContain(t.connection.offline)
})
