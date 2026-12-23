// @vitest-environment jsdom
import { afterEach, beforeEach, expect, test, vi } from 'vitest'
import type { AdminScreening, Auditorium, Movie } from '../../lib/catalog'

vi.mock('../../i18n', async (importOriginal) => {
  const { es } = await import('../../i18n/es')
  return { ...(await importOriginal<typeof import('../../i18n')>()), language: 'es', locale: 'es-ES', t: es }
})

const { t } = await import('../../i18n')
const { ApiError } = await import('../../lib/api')
const { catalogApi, queryKeys } = await import('../../lib/catalog')
const { button, click, field, mountAdmin, setValue } = await import('./adminTestKit')
const { ScreeningForm } = await import('./ScreeningForm')

const FAR = '2099-06-15T16:00:00.000Z'
const buyers: AdminScreening = {
  id: 's1',
  movieId: 'm1',
  auditoriumId: 'a1',
  hallName: 'Hall 1',
  capacity: 200,
  startsAt: FAR,
  endsAt: '2099-06-15T18:15:00.000Z',
  price: 8.5,
  status: 'Scheduled',
  movieTitle: 'Dune',
  heldSeats: 0,
  soldSeats: 6,
  paidOrders: 4,
  buyersWithoutEmail: 1,
}

let kit: ReturnType<typeof mountAdmin>
const onDone = vi.fn()
beforeEach(() => {
  kit = mountAdmin()
  kit.client.setQueryData(queryKeys.movies, [
    { id: 'm1', title: 'Dune', durationMinutes: 120, titleEs: null },
  ] as Movie[])
  kit.client.setQueryData(queryKeys.auditoriums, [
    { id: 'a1', name: 'Hall 1', lines: 10, columns: 21, capacity: 200, active: true, seats: [] },
  ] as Auditorium[])
  vi.spyOn(console, 'error').mockImplementation(() => {})
  onDone.mockReset()
  kit.render(<ScreeningForm defaultDate="2099-06-15" screening={buyers} onDone={onDone} />)
})
afterEach(() => {
  kit.unmount()
  vi.restoreAllMocks()
})

test('the form, the locked film and the confirmation speak Spanish', async () => {
  expect(field(kit.container, 'Película').hasAttribute('disabled')).toBe(true)
  expect(kit.container.textContent).toContain('Tiene ventas; para cambiar la película, cancélala y crea otra.')
  const confirm = vi.spyOn(window, 'confirm').mockReturnValue(true)
  vi.spyOn(catalogApi, 'updateScreening').mockResolvedValue(buyers)
  setValue(field(kit.container, 'Hora de inicio'), '20:30')
  await click(button(kit.container, 'Guardar'))
  expect(confirm).toHaveBeenCalledWith(
    '6 butacas vendidas a 4 compradores. 3 recibirán un correo con la nueva hora. ' +
      '1 compra de taquilla no tiene correo: avísale en taquilla.',
  )
  expect(onDone).toHaveBeenCalledWith('Guardado. Se avisará a 3 compradores.')
})

test('the hall and the overlap message speak Spanish', async () => {
  expect(kit.container.querySelector('dt')?.textContent).toBe('Sala')
  expect(kit.container.querySelector('dd')?.textContent).toBe('Sala 1')
  vi.spyOn(catalogApi, 'updateScreening').mockRejectedValue(new ApiError(409, 'x', { reason: 'overlap' }))
  await click(button(kit.container, 'Guardar'))
  expect(kit.container.querySelector('[role="alert"]')?.textContent).toBe(
    'Se solapa con otra sesión en Sala 1, contando el tiempo de limpieza entre ellas.',
  )
})

test('the notes and refusals speak Spanish', async () => {
  setValue(field(kit.container, 'Precio (€)'), '9')
  expect(kit.container.textContent).toContain('El nuevo precio solo se aplica a las ventas nuevas.')
  expect(t.screeningForm.tooClose).toBe('Con ventas, solo se puede mover una sesión a más de 2 horas de su inicio.')
  expect(t.screeningForm.refusals.sale_in_progress).toBe(
    'Se está completando una venta en esta sesión. Inténtalo en un momento.',
  )
  vi.spyOn(catalogApi, 'updateScreening').mockRejectedValue(new ApiError(409, 'x', { reason: 'has_sales' }))
  await click(button(kit.container, 'Guardar'))
  expect(kit.container.querySelector('[role="alert"]')?.textContent).toBe(t.screeningForm.refusals.has_sales)
})
