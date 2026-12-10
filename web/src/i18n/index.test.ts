import { expect, test } from 'vitest'
import { en } from './en'
import { es } from './es'
import { detectLanguage } from './index'

test('detectLanguage picks the first supported language', () => {
  expect(detectLanguage(['fr', 'es-ES'])).toBe('es')
  expect(detectLanguage(['de'])).toBe('en')
  expect(detectLanguage([])).toBe('en')
})

test('confirmCancelWithSales agrees in number in English', () => {
  expect(en.screenings.confirmCancelWithSales('Dune', '20:00', 1, 1)).toBe(
    'Cancel "Dune" at 20:00? 1 purchase (1 seat) will be refunded in full and the buyers emailed.',
  )
  expect(en.screenings.confirmCancelWithSales('Dune', '20:00', 2, 5)).toBe(
    'Cancel "Dune" at 20:00? 2 purchases (5 seats) will be refunded in full and the buyers emailed.',
  )
})

test('confirmCancelWithSales agrees in number in Spanish', () => {
  expect(es.screenings.confirmCancelWithSales('Dune', '20:00', 1, 1)).toBe(
    '¿Cancelar «Dune» a las 20:00? Se reembolsará íntegramente 1 compra (1 butaca) y se avisará por correo a los compradores.',
  )
  expect(es.screenings.confirmCancelWithSales('Dune', '20:00', 2, 5)).toBe(
    '¿Cancelar «Dune» a las 20:00? Se reembolsarán íntegramente 2 compras (5 butacas) y se avisará por correo a los compradores.',
  )
})
