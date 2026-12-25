// @vitest-environment jsdom
import { act } from 'react'
import { MemoryRouter } from 'react-router'
import { afterEach, expect, test, vi } from 'vitest'
import { AuthContext } from '../auth/context'
import { t } from '../i18n'
import { button, mountAdmin, until } from '../pages/admin/adminTestKit'
import { Layout } from './Layout'

vi.mock('../lib/offlineDoor/thisPhone', () => {
  throw new Error('The connection was lost before it was loaded.')
})

const kit = mountAdmin()
afterEach(() => kit.unmount())

test('staff can sign out although the code of the door cannot be loaded', async () => {
  const logout = vi.fn(async () => {})
  const user = { id: 'sara-id', email: 'sara@seatline.dev', displayName: 'Sara', roles: ['validator' as const] }
  const auth = { status: 'authenticated' as const, user, login: async () => user, logout, hasRole: () => true }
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
