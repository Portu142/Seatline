// @vitest-environment jsdom
import { act } from 'react'
import { MemoryRouter, Route, Routes } from 'react-router'
import { afterEach, beforeEach, expect, test, vi } from 'vitest'
import type { AuthContextValue } from '../../auth/context'
import type { AdminHall } from '../../lib/halls'

vi.mock('../../i18n', async (importOriginal) => {
  const { es } = await import('../../i18n/es')
  return { ...(await importOriginal<typeof import('../../i18n')>()), language: 'es', locale: 'es-ES', t: es }
})

const { AuthContext } = await import('../../auth/context')
const { ApiError } = await import('../../lib/api')
const { hallsApi } = await import('../../lib/halls')
const { button, click, field, mountAdmin, setValue } = await import('./adminTestKit')
const { HallEditorPage } = await import('./HallEditorPage')

const hall: AdminHall = {
  id: 'h4',
  name: 'Hall 4',
  plan: ['SS', '__', 'SA'],
  capacity: 4,
  active: true,
  upcomingScreenings: 0,
  planLocked: false,
}

const auth: AuthContextValue = {
  status: 'authenticated',
  user: { id: 'ana', email: 'ana@seatline.dev', displayName: 'Ana', roles: ['admin'] },
  login: () => Promise.reject(new Error('not here')),
  logout: () => Promise.resolve(),
  retry: async () => {},
  hasRole: () => true,
}

let kit: ReturnType<typeof mountAdmin>
beforeEach(() => {
  sessionStorage.clear()
  kit = mountAdmin()
  vi.spyOn(hallsApi, 'list').mockResolvedValue([{ ...hall, name: 'Hall 1' }])
})
afterEach(() => {
  kit.unmount()
  vi.restoreAllMocks()
})

async function open(address: string, now: AdminHall = hall) {
  vi.spyOn(hallsApi, 'get').mockResolvedValue(now)
  kit.render(
    <MemoryRouter initialEntries={[address]}>
      <AuthContext value={auth}>
        <Routes>
          <Route path="/admin/halls" element={<p>La lista</p>} />
          <Route path="/admin/halls/new" element={<HallEditorPage />} />
          <Route path="/admin/halls/:id" element={<HallEditorPage />} />
        </Routes>
      </AuthContext>
    </MemoryRouter>,
  )
  await settle()
}
async function settle() {
  for (let i = 0; i < 3; i++) await act(() => new Promise<void>((resolve) => setTimeout(resolve, 0)))
}
const text = () => kit.container.textContent ?? ''
const labels = () => [...kit.container.querySelectorAll('svg [aria-label]')].map((e) => e.getAttribute('aria-label'))

test('the name field shows "Sala 4" for Hall 4, and untouched it neither counts as a change nor renames the hall', async () => {
  const update = vi.spyOn(hallsApi, 'update').mockResolvedValue(hall)
  const confirm = vi.spyOn(window, 'confirm')
  await open('/admin/halls/h4')
  expect(text()).toContain('Editar Sala 4')
  expect(field(kit.container, 'Nombre').value).toBe('Sala 4')
  const event = new Event('beforeunload', { cancelable: true })
  window.dispatchEvent(event)
  expect(event.defaultPrevented).toBe(false)
  await click(button(kit.container, 'Guardar cambios'))
  await settle()
  expect(update).toHaveBeenCalledWith('h4', { name: 'Hall 4', plan: hall.plan })
  expect(confirm).not.toHaveBeenCalled()
})

test('a name typed goes as it was typed', async () => {
  const update = vi.spyOn(hallsApi, 'update').mockResolvedValue(hall)
  await open('/admin/halls/h4')
  setValue(field(kit.container, 'Nombre'), 'sala 5')
  await click(button(kit.container, 'Guardar cambios'))
  expect(update).toHaveBeenCalledWith('h4', { name: 'sala 5', plan: hall.plan })
})

test('cells and headers are named in Spanish', async () => {
  await open('/admin/halls/h4')
  for (const name of [
    'Columna 1: convertir en pasillo',
    'Fila A: convertir en pasillo',
    'Fila B, butaca 1, normal',
    'Fila B, butaca 2, accesible',
    'Línea 2: llenar de butacas',
    'Línea 2, columna 1, vacía',
  ]) {
    expect(labels()).toContain(name)
  }
})

test('a copy is proposed as Sala', async () => {
  await open('/admin/halls/new?from=h4')
  expect(text()).toContain('Sala nueva')
  expect(field(kit.container, 'Nombre').value).toBe('Sala 2')
})

test('what is locked says why, and so does a refusal', async () => {
  await open('/admin/halls/h4', { ...hall, planLocked: true })
  expect(text()).toContain('Esta sala tiene o ha tenido sesiones, así que su plano no se puede cambiar. Duplícala')
  vi.spyOn(hallsApi, 'update').mockRejectedValue(new ApiError(409, 'English', { reason: 'name_taken' }))
  setValue(field(kit.container, 'Nombre'), 'Sala 1')
  await click(button(kit.container, 'Guardar cambios'))
  await settle()
  expect(kit.container.querySelector('[role="alert"]')?.textContent).toBe('Ya hay otra sala con ese nombre.')
  expect(field(kit.container, 'Nombre').value).toBe('Sala 1')
})

test('what was recovered says so in Spanish', async () => {
  sessionStorage.setItem('seatline.hallDraft.ana:/admin/halls/h4', '{"plan":["A_"]}')
  await open('/admin/halls/h4')
  expect(text()).toContain('Hemos recuperado tu dibujo sin guardar.')
  await click(button(kit.container, 'Descartarlo'))
  await settle()
  expect(text()).not.toContain('Hemos recuperado')
})

test('a hall that changed since the draft says so in Spanish', async () => {
  const draft = { plan: ['A_'], base: { name: 'Hall 4', plan: ['S'] } }
  sessionStorage.setItem('seatline.hallDraft.ana:/admin/halls/h4', JSON.stringify(draft))
  await open('/admin/halls/h4')
  expect(text()).toContain('La sala ha cambiado desde entonces; si lo descartas, la verás como está ahora.')
})
