// @vitest-environment jsdom
import { MemoryRouter } from 'react-router'
import { afterEach, expect, test, vi } from 'vitest'
import { t } from '../i18n'
import { ApiError } from '../lib/api'
import { click, field, mountAdmin, setValue } from './admin/adminTestKit'
import { LoginPage } from './LoginPage'

const login = vi.fn()
vi.mock('../auth/useAuth', () => ({ useAuth: () => ({ status: 'anonymous', login }) }))

const page = mountAdmin()

afterEach(() => page.unmount())

test('a deactivated account is told so instead of "wrong password"', async () => {
  login.mockRejectedValue(new ApiError(401, 'Account deactivated', { title: 'Account deactivated' }))
  page.render(
    <MemoryRouter>
      <LoginPage />
    </MemoryRouter>,
  )
  setValue(field(page.container, t.login.email), 'ana@seatline.dev')
  setValue(field(page.container, t.login.password), 'whatever')

  await click(page.container.querySelector<HTMLButtonElement>('button[type="submit"]')!)

  expect(page.container.querySelector('[role="alert"]')?.textContent).toBe(
    'This account is deactivated. Ask the box office.',
  )
})
