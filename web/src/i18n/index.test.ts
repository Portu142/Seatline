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
  expect(en.screenings.confirmCancelWithSales('Dune', '20:00', 'Hall 2', 1, 1)).toBe(
    'Cancel "Dune" at 20:00 in Hall 2? 1 purchase (1 seat) will be refunded in full.',
  )
  expect(en.screenings.confirmCancelWithSales('Dune', '20:00', 'Hall 2', 2, 5)).toBe(
    'Cancel "Dune" at 20:00 in Hall 2? 2 purchases (5 seats) will be refunded in full.',
  )
})

test('confirmCancelWithSales agrees in number in Spanish', () => {
  expect(es.screenings.confirmCancelWithSales('Dune', '20:00', 'Sala 2', 1, 1)).toBe(
    '¿Cancelar «Dune» a las 20:00 en Sala 2? Se reembolsará íntegramente 1 compra (1 butaca).',
  )
  expect(es.screenings.confirmCancelWithSales('Dune', '20:00', 'Sala 2', 2, 5)).toBe(
    '¿Cancelar «Dune» a las 20:00 en Sala 2? Se reembolsarán íntegramente 2 compras (5 butacas).',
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

test('the box office confirm line drops the seats when none is ticked', () => {
  expect(en.adminOrders.confirm('ana@seatline.dev', '€0.00', '')).toBe(
    "Cancel ana@seatline.dev's purchase? They will be refunded €0.00.",
  )
  expect(es.adminOrders.confirm('ana@seatline.dev', '0,00 €', '')).toBe(
    '¿Anular la compra de ana@seatline.dev? Se le devolverán 0,00 €.',
  )
})

test('the order page explains a box office cancel', () => {
  expect(en.order.refundReasons.box_office_cancelled).toBe(
    'The box office cancelled this purchase. We refunded your money.',
  )
  expect(es.order.refundReasons.box_office_cancelled).toBe(
    'La taquilla ha anulado esta compra. Te hemos devuelto el dinero.',
  )
})

test('the customer chooses the seats to cancel in English', () => {
  expect(en.order.cancelDialog.legend).toBe('Seats to cancel')
  expect(en.order.cancelDialog.seatOption('G8', '€7.88')).toBe('G8 · €7.88')
  expect(en.order.cancelRefusals.ticket_used).toBe('One of the seats you chose has already been used at the door.')
  expect(en.order.cancelRefusals.already_cancelled).toBe(
    'Some of those seats were already cancelled. Check your purchase and try again.',
  )
})

test('the customer chooses the seats to cancel in Spanish', () => {
  expect(es.order.cancelDialog.legend).toBe('Butacas que cancelas')
  expect(es.order.cancelDialog.seatOption('G8', '7,88 €')).toBe('G8 · 7,88 €')
  expect(es.order.cancelRefusals.ticket_used).toBe('Una de las butacas que elegiste ya se ha usado en la puerta.')
  expect(es.order.cancelRefusals.already_cancelled).toBe(
    'Alguna de esas butacas ya estaba cancelada. Revisa tu compra y vuelve a intentarlo.',
  )
})

test('the refunds list reads naturally in English', () => {
  expect(en.order.refunds.heading).toBe('Refunds')
  expect(en.order.refunds.row('2 Dec, 10:00', 'G8, G9', '€15.75')).toBe('2 Dec, 10:00 · G8, G9 · €15.75')
  expect(en.order.refunds.row('2 Dec, 10:00', null, '€15.75')).toBe('2 Dec, 10:00 · €15.75')
  expect(en.order.refunds.pending).toBe('Refund in progress')
  expect(en.order.refunds.done).toBe('Refunded')
  expect(en.order.refunds.reasons).toEqual({
    customer_cancelled: 'Cancelled by you',
    box_office_cancelled: 'Cancelled by the box office',
    screening_cancelled: 'Screening cancelled',
    email_undeliverable: 'We couldn’t send your tickets',
    seats_taken: 'Seats taken before your payment arrived',
    screening_started: 'The screening had started',
    duplicate_payment: 'Duplicate payment',
  })
})

test('the refunds list reads naturally in Spanish', () => {
  expect(es.order.refunds.heading).toBe('Devoluciones')
  expect(es.order.refunds.row('2 dic, 10:00', 'G8, G9', '15,75 €')).toBe('2 dic, 10:00 · G8, G9 · 15,75 €')
  expect(es.order.refunds.row('2 dic, 10:00', null, '15,75 €')).toBe('2 dic, 10:00 · 15,75 €')
  expect(es.order.refunds.pending).toBe('Devolución en curso')
  expect(es.order.refunds.done).toBe('Devuelto')
  expect(es.order.refunds.reasons).toEqual({
    customer_cancelled: 'Cancelada por ti',
    box_office_cancelled: 'Anulada por la taquilla',
    screening_cancelled: 'Sesión cancelada',
    email_undeliverable: 'No pudimos enviarte las entradas',
    seats_taken: 'Butacas ocupadas antes de que llegara tu pago',
    screening_started: 'La sesión ya había empezado',
    duplicate_payment: 'Pago duplicado',
  })
})

test('the box office chooses the seats to cancel, in both languages', () => {
  expect(en.adminOrders.legend).toBe('Seats to cancel')
  expect(en.adminOrders.seatOption('J14', '€8.50')).toBe('J14 · €8.50')
  expect(en.adminOrders.seatsCancelled('€8.50')).toBe('Seats cancelled. €8.50 refunded.')
  expect(en.adminOrders.refusals.ticket_used).toBe('One of those seats has already been used at the door.')
  expect(en.adminOrders.refusals.already_cancelled).toBe('Some of those seats were already cancelled.')
  expect(es.adminOrders.legend).toBe('Butacas que se anulan')
  expect(es.adminOrders.seatsCancelled('8,50 €')).toBe('Butacas anuladas. Se han devuelto 8,50 €.')
  expect(es.adminOrders.refusals.ticket_used).toBe('Una de esas butacas ya se ha usado en la puerta.')
  expect(es.adminOrders.refusals.already_cancelled).toBe('Alguna de esas butacas ya estaba anulada.')
})

test('failed-confirmation outcomes claim no cause and no customer account', () => {
  expect(en.emails.outcomes.refunded).toBe('The purchase was cancelled and refunded.')
  expect(es.emails.outcomes.refunded).toBe('La compra se anuló y se reembolsó.')
  expect(en.emails.outcomes.kept).toBe('The customer has the tickets but not the email.')
  expect(es.emails.outcomes.kept).toBe('El cliente tiene las entradas, pero no el correo.')
})
test('Spanish calls a screening a sesión in the activity log', () => {
  const sentences = Object.values(es.activity.sentences) as ((a: never) => string)[]
  const a = {
    who: 'X',
    label: 'L',
    date: '19/12',
    time: '20:00',
    auditorium: 'Sala 1',
    orders: 1,
    seats: 2,
    amount: '1 €',
    entries: [{ date: '19/12', time: '20:00', name: 'Y' }, null],
    otherScreening: null,
  }
  expect(es.activity.sentences['screening.created'](a as never)).toContain('sesión')
  expect(es.activity.sentences['screening.cancelled'](a as never)).toContain('sesión')
  expect(sentences.map((f) => f(a as never)).join(' ')).not.toMatch(/\bpases?\b/i)
  expect(es.activity.kinds.screenings).toBe('Sesiones')
})

test('the home page names no hall', () => {
  expect(en.home.lede).toContain('Pick your seat on a live map of the hall, ')
  expect(es.home.lede).toContain('Elige tu butaca en el mapa en directo de la sala, ')
})

test('the hall is named in the map and at the door, in Spanish too', () => {
  expect(es.screening.mapLabel('Sala 2')).toBe('Mapa de butacas: Sala 2')
  expect(es.door.otherScreeningToday('Dune', '20:00', 'Sala 2')).toBe('Es para Dune, hoy a las 20:00 en Sala 2.')
  expect(es.screeningForm.overlap('Sala 2')).toContain('Sala 2')
})

test('acting on a screening names its hall in Spanish', () => {
  expect(es.screenings.editLabel('Dune', '20:00', 'Sala 2')).toBe('Editar Dune a las 20:00 en Sala 2')
  expect(es.screenings.cancelLabel('Dune', '20:00', 'Sala 2')).toBe('Cancelar Dune a las 20:00 en Sala 2')
  expect(es.screenings.confirmCancel('Dune', '20:00', 'Sala 2')).toBe(
    '¿Cancelar la sesión de «Dune» a las 20:00 en Sala 2?',
  )
  expect(es.occupancy.openMap('Dune', '20:00', 'Sala 2')).toBe('Mapa de sala de Dune a las 20:00 en Sala 2')
  expect(es.screeningForm.hallRefused('Sala 2')).toBe(
    'Sala 2 ya no admite sesiones nuevas. Revisa la sala e inténtalo de nuevo.',
  )
})
