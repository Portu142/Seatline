// @vitest-environment jsdom
import { act } from 'react'
import { MemoryRouter } from 'react-router'
import { afterEach, beforeEach, expect, test, vi } from 'vitest'
import type { AdminEmail } from '../../lib/adminEmails'

vi.mock('../../i18n', async (importOriginal) => {
  const { es } = await import('../../i18n/es')
  return { ...(await importOriginal<typeof import('../../i18n')>()), language: 'es', locale: 'es-ES', t: es }
})

const { adminEmailsApi } = await import('../../lib/adminEmails')
const { mountAdmin } = await import('./adminTestKit')
const { EmailsPage } = await import('./EmailsPage')

const failed: AdminEmail = {
  id: 'e1',
  createdAt: '2026-12-19T12:00:00Z',
  to: 'ana@seatline.dev',
  kind: 'cancellation',
  state: 'failed',
  attempts: 3,
  maxAttempts: 6,
  nextAttemptAt: null,
  lastError: 'Mailbox full',
  orderId: 'o1',
  orderCode: 'A1B2C3D4',
  outcome: 'notTold',
}
const retrying: AdminEmail = {
  ...failed,
  id: 'e2',
  to: 'bea@seatline.dev',
  kind: 'confirmation',
  state: 'retrying',
  attempts: 1,
  nextAttemptAt: '2026-12-19T12:30:00Z',
  outcome: 'retrying',
}

let kit: ReturnType<typeof mountAdmin>
beforeEach(() => {
  kit = mountAdmin()
  vi.spyOn(adminEmailsApi, 'list').mockResolvedValue({ emails: [failed, retrying], next: null, failedNotices: 1 })
})
afterEach(() => {
  kit.unmount()
  vi.restoreAllMocks()
})

test('the emails tab speaks Spanish', async () => {
  await act(async () => {
    kit.render(
      <MemoryRouter>
        <EmailsPage />
      </MemoryRouter>,
    )
  })
  await act(async () => {
    await new Promise((resolve) => setTimeout(resolve, 0))
  })
  await vi.waitFor(() => expect(kit.container.textContent).toContain('ana@seatline.dev'))
  const text = kit.container.textContent ?? ''
  expect(kit.container.querySelector('h2')!.textContent).toBe('Correos')
  expect(text).toContain('Aviso de cancelación')
  expect(text).toContain('Confirmación')
  expect(text).toContain('3 de 6')
  expect(text).toContain('1 de 6')
  expect(text).toContain('Fallido')
  expect(text).toContain('Reintentando')
  expect(text).toContain('El cliente no sabe que se canceló su compra')
  expect(text).toContain('Siguiente intento: 19 dic, 13:30')
  expect([...kit.container.querySelectorAll('button')].map((b) => b.textContent)).toContain('Reintentar')
})

test('the empty state speaks Spanish', async () => {
  vi.mocked(adminEmailsApi.list).mockResolvedValue({ emails: [], next: null, failedNotices: 0 })
  await act(async () => {
    kit.render(
      <MemoryRouter>
        <EmailsPage />
      </MemoryRouter>,
    )
  })
  await act(async () => {
    await new Promise((resolve) => setTimeout(resolve, 0))
  })
  await vi.waitFor(() => expect(kit.container.textContent).toContain('Ningún correo ha fallado.'))
  expect(kit.container.textContent).toContain('Lo que no se pueda entregar aparecerá aquí.')
})

test('a failed time change notice speaks Spanish and can be retried', async () => {
  vi.mocked(adminEmailsApi.list).mockResolvedValue({
    emails: [{ ...failed, kind: 'rescheduled', outcome: 'notToldTime' }],
    next: null,
    failedNotices: 1,
  })
  await act(async () => {
    kit.render(
      <MemoryRouter>
        <EmailsPage />
      </MemoryRouter>,
    )
  })
  await act(async () => {
    await new Promise((resolve) => setTimeout(resolve, 0))
  })
  await vi.waitFor(() => expect(kit.container.textContent).toContain('ana@seatline.dev'))
  const text = kit.container.textContent ?? ''
  expect(text).toContain('Aviso de cambio de hora')
  expect(text).toContain('El cliente no sabe la nueva hora.')
  expect([...kit.container.querySelectorAll('button')].map((b) => b.textContent)).toContain('Reintentar')
})
