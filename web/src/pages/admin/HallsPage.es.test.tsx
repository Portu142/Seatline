// @vitest-environment jsdom
import { act } from 'react'
import { MemoryRouter } from 'react-router'
import { afterEach, beforeEach, expect, test, vi } from 'vitest'
import type { AdminHall } from '../../lib/halls'

vi.mock('../../i18n', async (importOriginal) => {
  const { es } = await import('../../i18n/es')
  return { ...(await importOriginal<typeof import('../../i18n')>()), language: 'es', locale: 'es-ES', t: es }
})

const { ApiError } = await import('../../lib/api')
const { hallRefusal, hallsApi } = await import('../../lib/halls')
const { button, click, mountAdmin } = await import('./adminTestKit')
const { HallsPage } = await import('./HallsPage')

const hall: AdminHall = {
  id: 'h2',
  name: 'Hall 2',
  plan: ['SS_SA'],
  capacity: 4,
  active: true,
  upcomingScreenings: 3,
  planLocked: false,
}

let kit: ReturnType<typeof mountAdmin>
beforeEach(async () => {
  kit = mountAdmin()
  vi.spyOn(hallsApi, 'list').mockResolvedValue([
    hall,
    { ...hall, id: 'h3', name: 'Hall 3', capacity: 1, active: false, upcomingScreenings: 1 },
    { ...hall, id: 'h4', name: 'Hall Dorada', upcomingScreenings: 0 },
  ])
  kit.render(
    <MemoryRouter>
      <HallsPage />
    </MemoryRouter>,
  )
  for (let i = 0; i < 2; i++) await act(() => new Promise<void>((resolve) => setTimeout(resolve, 0)))
})
afterEach(() => {
  kit.unmount()
  vi.restoreAllMocks()
})

test('in Spanish a numbered hall is a Sala wherever it is named', () => {
  const text = kit.container.textContent ?? ''
  for (const words of ['Salas', 'Añadir sala', 'Sala 2', '4 butacas', 'Activa', '3 sesiones próximas']) {
    expect(text).toContain(words)
  }
  for (const words of ['1 butaca', 'Inactiva', '1 sesión próxima', 'Hall Dorada', 'Sin sesiones próximas']) {
    expect(text).toContain(words)
  }
  expect(kit.container.innerHTML).not.toMatch(/Hall \d/)
  const labels = [...kit.container.querySelectorAll('li:first-child [aria-label]')].map((e) =>
    e.getAttribute('aria-label'),
  )
  expect(labels).toEqual(['Plano de Sala 2', 'Editar Sala 2', 'Duplicar Sala 2', 'Desactivar Sala 2', 'Borrar Sala 2'])
})

test('in Spanish the questions name the hall as Sala', async () => {
  const confirm = vi.spyOn(window, 'confirm').mockReturnValue(false)
  await click(button(kit.container, 'Desactivar Sala 2'))
  expect(confirm).toHaveBeenLastCalledWith(
    '¿Desactivar «Sala 2»? Dejará de ofrecerse para sesiones nuevas. Las ya programadas siguen con normalidad.',
  )
  await click(button(kit.container, 'Borrar Sala 2'))
  expect(confirm).toHaveBeenLastCalledWith('¿Borrar «Sala 2»? No se puede deshacer.')
})

test('in Spanish each refusal has its text', () => {
  const refused = (reason: string) => hallRefusal(new ApiError(409, 'English', { reason }))
  expect(refused('name_taken')).toBe('Ya hay otra sala con ese nombre.')
  expect(refused('has_screenings')).toBe(
    'Esta sala tiene o ha tenido sesiones, así que su plano no se puede cambiar y no se puede borrar. Puedes desactivarla.',
  )
  expect(refused('has_upcoming_screenings')).toBe(
    'Esta sala tiene sesiones próximas, así que su nombre no se puede cambiar hasta que terminen.',
  )
  expect(refused('last_active')).toBe('El cine necesita al menos una sala activa.')
  expect(refused('too_many')).toBe('El cine ya tiene 20 salas, el máximo.')
  expect(hallRefusal(new ApiError(404, 'Hall not found.'))).toBe('Esta sala ya no existe.')
})
