// @vitest-environment jsdom
import { act } from 'react'
import { afterEach, beforeEach, expect, test, vi } from 'vitest'

vi.mock('../i18n', async (importOriginal) => {
  const { es } = await import('../i18n/es')
  return { ...(await importOriginal<typeof import('../i18n')>()), language: 'es', locale: 'es-ES', t: es }
})

const { t } = await import('../i18n')
const { demoApi } = await import('../lib/demo')
const { mountAdmin } = await import('../pages/admin/adminTestKit')
const { DemoStrip } = await import('./DemoStrip')

let kit: ReturnType<typeof mountAdmin>
beforeEach(() => {
  kit = mountAdmin()
})
afterEach(() => {
  kit.unmount()
  vi.restoreAllMocks()
})

async function strip(resetEveryHours: number) {
  vi.spyOn(demoApi, 'status').mockResolvedValue({
    publicDemo: true,
    resetEveryHours,
    nextResetAt: new Date(2099, 11, 23, 14, 5).toISOString(),
  })
  kit.render(<DemoStrip />)
  for (let i = 0; i < 2; i++) await act(() => new Promise<void>((resolve) => setTimeout(resolve, 0)))
  return kit.container.textContent
}

test('in Spanish the strip says the demo resets every day and when', async () => {
  expect(await strip(24)).toBe(
    'Demo pública: prueba lo que quieras. Todo se reinicia cada día. Próximo reinicio: 23 dic, 14:05.',
  )
})

test('in Spanish other intervals are said in hours', async () => {
  expect(await strip(12)).toBe(
    'Demo pública: prueba lo que quieras. Todo se reinicia cada 12 horas. Próximo reinicio: 23 dic, 14:05.',
  )
})

test('the other public demo texts read as agreed in Spanish', () => {
  expect(t.demo.label).toBe('Demo pública')
  expect(t.demo.warning).toBe('Demo pública: no pongas emails reales ni contraseñas que uses en otros sitios.')
  expect(t.movieForm.errors.posterOwn).toBe('El póster debe ser uno de la web, por ejemplo /posters/glass-orchard.svg')
  expect(t.errors.demoRestarting).toBe('La demo se está reiniciando. Inténtalo de nuevo en unos segundos.')
})
