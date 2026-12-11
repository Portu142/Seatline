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
    'Cancel "Dune" at 20:00? 1 purchase (1 seat) will be refunded in full.',
  )
  expect(en.screenings.confirmCancelWithSales('Dune', '20:00', 2, 5)).toBe(
    'Cancel "Dune" at 20:00? 2 purchases (5 seats) will be refunded in full.',
  )
})

test('confirmCancelWithSales agrees in number in Spanish', () => {
  expect(es.screenings.confirmCancelWithSales('Dune', '20:00', 1, 1)).toBe(
    '¿Cancelar «Dune» a las 20:00? Se reembolsará íntegramente 1 compra (1 butaca).',
  )
  expect(es.screenings.confirmCancelWithSales('Dune', '20:00', 2, 5)).toBe(
    '¿Cancelar «Dune» a las 20:00? Se reembolsarán íntegramente 2 compras (5 butacas).',
  )
})

test('the box office confirms a cancel in English', () => {
  expect(en.adminOrders.confirm('ana@seatline.dev', '€17.00', 'J14, J15')).toBe(
    "Cancel ana@seatline.dev's purchase? They will be refunded €17.00 (J14, J15).",
  )
  expect(en.admin.orders).toBe('Purchases')
  expect(en.adminOrders.cancelAction).toBe('Cancel')
})

test('the box office confirms a cancel in Spanish', () => {
  expect(es.adminOrders.confirm('ana@seatline.dev', '17,00 €', 'J14, J15')).toBe(
    '¿Anular la compra de ana@seatline.dev? Se le devolverán 17,00 € (J14, J15).',
  )
  expect(es.admin.orders).toBe('Compras')
  expect(es.adminOrders.cancelAction).toBe('Anular')
})

test('the order page explains a box office cancel', () => {
  expect(en.order.refundReasons.box_office_cancelled).toBe(
    'The box office cancelled this purchase. We refunded your money.',
  )
  expect(es.order.refundReasons.box_office_cancelled).toBe(
    'La taquilla ha anulado esta compra. Te hemos devuelto el dinero.',
  )
})
