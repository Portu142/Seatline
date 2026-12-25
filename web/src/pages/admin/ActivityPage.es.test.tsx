// @vitest-environment jsdom
import { act } from 'react'
import { MemoryRouter } from 'react-router'
import { afterEach, beforeEach, expect, test, vi } from 'vitest'
import type { ActivityEntry } from '../../lib/activity'

vi.mock('../../i18n', async (importOriginal) => {
  const { es } = await import('../../i18n/es')
  return { ...(await importOriginal<typeof import('../../i18n')>()), language: 'es', locale: 'es-ES', t: es }
})

const { activityApi } = await import('../../lib/activity')
const { button, click, mountAdmin, until } = await import('./adminTestKit')
const { ActivityPage } = await import('./ActivityPage')

const base = { actorId: 'u1', actorName: 'Daniel Ruiz', subjectId: 's1' }
const cancelled: ActivityEntry = {
  ...base,
  id: 'e1',
  at: '2026-12-19T12:00:00Z',
  action: 'screening.cancelled',
  subjectLabel: 'Dune',
  data: { startsAt: '2026-12-20T19:00:00Z', orders: 34, amount: 412.5 },
}
const edited: ActivityEntry = {
  ...base,
  id: 'e2',
  at: '2026-12-19T11:00:00Z',
  action: 'movie.updated',
  subjectLabel: 'Dune',
  data: { changes: [{ field: 'durationMinutes', before: 155, after: 166 }] },
}
const system: ActivityEntry = {
  id: 'e3',
  at: '2026-12-19T10:00:00Z',
  actorId: null,
  actorName: '',
  action: 'order.auto_cancelled',
  subjectId: 's3',
  subjectLabel: 'A1B2C3D4',
  data: { amount: 17 },
}

let kit: ReturnType<typeof mountAdmin>
beforeEach(() => {
  kit = mountAdmin()
  vi.spyOn(activityApi, 'list').mockResolvedValue({ entries: [cancelled, edited, system], next: null, actors: [] })
})
afterEach(() => {
  kit.unmount()
  vi.restoreAllMocks()
})

test('the activity tab speaks Spanish: sentences, euro format and changes', async () => {
  await act(async () => {
    kit.render(
      <MemoryRouter>
        <ActivityPage />
      </MemoryRouter>,
    )
  })
  await until(() => expect(kit.container.textContent).toContain('Dune'))
  const text = kit.container.textContent ?? ''
  expect(kit.container.querySelector('h2')!.textContent).toBe('Actividad')
  expect(text).toContain(
    'Daniel Ruiz canceló la sesión de Dune del 20/12 a las 20:00: 34 compras por reembolsar, 412,50\u00a0€',
  )
  expect(text).toContain('Daniel Ruiz editó la película Dune')
  expect(text).toContain(
    'El sistema anuló la compra A1B2C3D4 porque no se pudo entregar su correo de confirmación: 17,00\u00a0€ reembolsados',
  )
  await click(button(kit.container, 'Ver cambios'))
  expect(kit.container.textContent).toContain('Duración (minutos): 155 → 166')
})
