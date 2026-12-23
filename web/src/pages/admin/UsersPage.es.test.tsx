// @vitest-environment jsdom
import { act } from 'react'
import { afterEach, beforeEach, expect, test, vi } from 'vitest'
import type { AdminUser } from '../../lib/users'

vi.mock('../../i18n', async (importOriginal) => {
  const { es } = await import('../../i18n/es')
  return { ...(await importOriginal<typeof import('../../i18n')>()), language: 'es', locale: 'es-ES', t: es }
})

const { t } = await import('../../i18n')
const { ApiError } = await import('../../lib/api')
const { usersApi } = await import('../../lib/users')
const { demoApi } = await import('../../lib/demo')
const { button, click, field, mountAdmin, setValue } = await import('./adminTestKit')
const { UsersPage } = await import('./UsersPage')

const ana: AdminUser = {
  id: 'u1',
  displayName: 'Ana García',
  email: 'ana@cine.es',
  role: 'validator',
  active: true,
  createdAt: '2026-11-27T10:00:00Z',
  lastSeenAt: null,
  locked: null,
}

let kit: ReturnType<typeof mountAdmin>
beforeEach(async () => {
  HTMLDialogElement.prototype.showModal = function () {
    this.setAttribute('open', '')
  }
  HTMLDialogElement.prototype.close = function () {
    this.removeAttribute('open')
  }
  kit = mountAdmin()
  vi.spyOn(demoApi, 'status').mockResolvedValue({ publicDemo: false, resetEveryHours: null, nextResetAt: null })
  vi.spyOn(usersApi, 'list').mockResolvedValue({
    users: [
      ana,
      { ...ana, id: 'u2', displayName: 'Daniel Ruiz', locked: 'self' },
      { ...ana, id: 'u3', displayName: 'Sara Núñez', locked: 'demo' },
    ],
    total: 3,
    page: 1,
    pageSize: 50,
  })
  kit.render(<UsersPage />)
  await settle()
})
afterEach(() => {
  kit.unmount()
  vi.restoreAllMocks()
})

/** The query client reports a result one timer after it arrives, so one tick is not enough. */
async function settle() {
  for (let i = 0; i < 2; i++) await act(() => new Promise<void>((resolve) => setTimeout(resolve, 0)))
}

test('in Spanish the rows say the role, state, dates and why some have no buttons', () => {
  const text = kit.container.textContent ?? ''
  for (const word of ['Control de acceso', 'Activa', '27 nov 2026', 'Nunca', 'Tu cuenta', 'Cuenta de demo']) {
    expect(text).toContain(word)
  }
})

test('in Spanish a taken email warns to check whose it is', async () => {
  vi.spyOn(usersApi, 'create').mockRejectedValue(new ApiError(409, 'taken', { reason: 'email_taken' }))
  await click(button(kit.container, t.users.add))
  setValue(field(kit.container, t.staffForm.name), 'Eva Sanz')
  setValue(field(kit.container, t.staffForm.email), 'eva@cine.es')
  setValue(field(kit.container, t.staffForm.password), 'Secreta1')
  await click(kit.container.querySelector<HTMLButtonElement>('dialog button[type="submit"]')!)
  await settle()
  expect(kit.container.querySelector('dialog [role="alert"]')?.textContent).toBe(
    'Ya hay una cuenta con ese email. Los emails no se verifican: confirma con la persona que es suya antes de cambiarle el rol.',
  )
})

test('in Spanish giving a customer a staff role warns that emails are not verified', () => {
  expect(t.roleForm.unverifiedWarning('Ana García')).toBe(
    'Los emails no se verifican. Confirma con Ana García que esta cuenta es suya.',
  )
})

test('in Spanish the count and the role button read naturally', () => {
  expect(kit.container.querySelector('[data-testid="users-summary"]')?.textContent).toBe('3 cuentas')
  expect(button(kit.container, 'Cambiar rol de Ana García').textContent).toBe('Cambiar rol')
  expect(t.users.count(1)).toBe('1 cuenta')
})
