// @vitest-environment jsdom
import { afterEach, describe, expect, test, vi } from 'vitest'
import { t } from '../i18n'
import { es } from '../i18n/es'
import { tokens } from './api'
import {
  ACTIVITY_CATEGORIES,
  activityApi,
  activityKeys,
  activityRange,
  describeChange,
  describeEntry,
  type ActivityEntry,
} from './activity'

afterEach(() => {
  vi.unstubAllGlobals()
  vi.restoreAllMocks()
})

const ZONE = 'Europe/Madrid'

const entry = (
  action: string,
  label: string,
  data: Record<string, unknown> = {},
  actor = 'Daniel Ruiz',
): ActivityEntry => ({
  id: 'e1',
  at: '2026-12-19T10:00:00Z',
  actorId: actor === '' ? null : 'u1',
  actorName: actor,
  action,
  subjectId: 's1',
  subjectLabel: label,
  data,
})

const sentence = (e: ActivityEntry) => describeEntry(e, t, ZONE)

test('a cancelled screening names the local start, the orders to refund and the amount', () => {
  const e = entry('screening.cancelled', 'Dune', { startsAt: '2026-12-20T19:00:00Z', orders: 34, amount: 412.5 })
  expect(sentence(e)).toBe('Daniel Ruiz cancelled the 20/12 20:00 screening of Dune: 34 orders to refund, €412.50')
  expect(
    sentence(entry('screening.cancelled', 'Dune', { startsAt: '2026-12-20T19:00:00Z', orders: 1, amount: 8.5 })),
  ).toBe('Daniel Ruiz cancelled the 20/12 20:00 screening of Dune: 1 order to refund, €8.50')
})

test('an edited screening names the old start and the buyers told, singular and plural', () => {
  const edited = (notified: number) =>
    entry('screening.updated', 'Dune', {
      startsAt: '2026-12-20T19:00:00Z',
      changes: [{ field: 'startsAt', before: '2026-12-20T19:00:00Z', after: '2026-12-21T19:00:00Z' }],
      notified,
    })
  expect(sentence(edited(0))).toBe('Daniel Ruiz changed the screening of Dune on 20/12 at 20:00')
  expect(sentence(edited(1))).toBe('Daniel Ruiz changed the screening of Dune on 20/12 at 20:00 and notified 1 buyer')
  expect(sentence(edited(34))).toBe(
    'Daniel Ruiz changed the screening of Dune on 20/12 at 20:00 and notified 34 buyers',
  )
  expect(describeEntry(edited(0), es, ZONE, 'es-ES')).toBe('Daniel Ruiz cambió la sesión de Dune del 20/12 a las 20:00')
  expect(describeEntry(edited(1), es, ZONE, 'es-ES')).toBe(
    'Daniel Ruiz cambió la sesión de Dune del 20/12 a las 20:00 y avisó a 1 comprador',
  )
  expect(describeEntry(edited(34), es, ZONE, 'es-ES')).toBe(
    'Daniel Ruiz cambió la sesión de Dune del 20/12 a las 20:00 y avisó a 34 compradores',
  )
})

test('a price-only edit still names the screening, in cinema time', () => {
  // 23:30 UTC on 20 December is 00:30 on 21 December in Madrid.
  const priced = entry('screening.updated', 'Dune', {
    startsAt: '2026-12-20T23:30:00Z',
    changes: [{ field: 'price', before: 8, after: 9.5 }],
    notified: 0,
  })
  expect(sentence(priced)).toBe('Daniel Ruiz changed the screening of Dune on 21/12 at 00:30')
})

test('an edited or cancelled screening names its hall', () => {
  const at = { startsAt: '2026-12-20T19:00:00Z', auditorium: 'Hall 2' }
  const cases: Array<[ActivityEntry, string, string]> = [
    [
      entry('screening.updated', 'Dune', { ...at, notified: 0 }),
      'Daniel Ruiz changed the screening of Dune on 20/12 at 20:00 in Hall 2',
      'Daniel Ruiz cambió la sesión de Dune del 20/12 a las 20:00 en Sala 2',
    ],
    [
      entry('screening.updated', 'Dune', { ...at, notified: 1 }),
      'Daniel Ruiz changed the screening of Dune on 20/12 at 20:00 in Hall 2 and notified 1 buyer',
      'Daniel Ruiz cambió la sesión de Dune del 20/12 a las 20:00 en Sala 2 y avisó a 1 comprador',
    ],
    [
      entry('screening.cancelled', 'Dune', { ...at, orders: 1, amount: 0 }),
      'Daniel Ruiz cancelled the 20/12 20:00 screening of Dune in Hall 2: 1 order to refund, €0.00',
      'Daniel Ruiz canceló la sesión de Dune del 20/12 a las 20:00 en Sala 2: 1 compra por reembolsar, 0,00 €',
    ],
  ]
  for (const [e, english, spanish] of cases) {
    expect(sentence(e)).toBe(english)
    expect(describeEntry(e, es, ZONE, 'es-ES').replace(/\u00a0/g, ' ')).toBe(spanish)
  }
})

test('an older edit entry without the start reads without a date', () => {
  const old = entry('screening.updated', 'Dune', { changes: [{ field: 'price', before: 8, after: 9.5 }], notified: 0 })
  expect(sentence(old)).toBe('Daniel Ruiz changed the screening of Dune')
  expect(describeEntry(old, es, ZONE, 'es-ES')).toBe('Daniel Ruiz cambió la sesión de Dune')
  expect(sentence(entry('screening.updated', 'Dune'))).toBe('Daniel Ruiz changed the screening of Dune')
})

test('the rows of a screening edit show cinema time, euros and titles with their own labels', () => {
  const act = 'screening.updated'
  expect(
    describeChange(
      { field: 'startsAt', before: '2026-12-20T19:00:00Z', after: '2026-12-21T23:30:00Z' },
      t,
      act,
      ZONE,
      'en',
    ),
  ).toBe('Time: 20/12 20:00 → 22/12 00:30')
  expect(describeChange({ field: 'price', before: 8, after: 9.5 }, t, act, ZONE, 'en')).toBe('Price: €8.00 → €9.50')
  expect(describeChange({ field: 'movie', before: 'Dune', after: 'Heat' }, t, act, ZONE, 'en')).toBe(
    'Film: Dune → Heat',
  )
  expect(
    describeChange(
      { field: 'startsAt', before: '2026-12-20T19:00:00Z', after: '2026-12-21T19:00:00Z' },
      es,
      act,
      ZONE,
      'es-ES',
    ),
  ).toBe('Hora: 20/12 20:00 → 21/12 20:00')
  expect(describeChange({ field: 'movie', before: 'Dune', after: 'Heat' }, es, act, ZONE, 'es-ES')).toBe(
    'Película: Dune → Heat',
  )
  expect(describeChange({ field: 'price', before: 8, after: 9.5 }, es, act, ZONE, 'es-ES')).toMatch(
    /^Precio: 8,00\s€ → 9,50\s€$/,
  )
})

test('the screening labels do not leak into other entries', () => {
  expect(describeChange({ field: 'price', before: 8, after: 9.5 }, t, 'tariff.updated')).toBe('price: 8 → 9.5')
  expect(describeChange({ field: 'title', before: 'A', after: 'B' }, t, 'screening.updated')).toBe('Title: A → B')
})

test('the screening start is shown in cinema time across the DST change', () => {
  // 22:30 UTC on 28 March 2026 is 23:30 in Madrid (CET); 22:30 UTC on 1 April is 00:30 on 2 April (CEST).
  const winter = entry('screening.created', 'Dune', { startsAt: '2026-03-28T22:30:00Z', auditorium: 'Hall 1' })
  const summer = entry('screening.created', 'Dune', { startsAt: '2026-04-01T22:30:00Z', auditorium: 'Hall 1' })
  expect(sentence(winter)).toBe('Daniel Ruiz scheduled the 28/03 23:30 screening of Dune in Hall 1')
  expect(sentence(summer)).toBe('Daniel Ruiz scheduled the 02/04 00:30 screening of Dune in Hall 1')
  expect(describeEntry(summer, es, ZONE, 'es-ES')).toContain('en Sala 1')
})

test('every action code has its sentence in English', () => {
  const cases: Array<[ActivityEntry, string]> = [
    [entry('movie.created', 'Dune'), 'Daniel Ruiz created the film Dune'],
    [entry('movie.updated', 'Dune'), 'Daniel Ruiz edited the film Dune'],
    [entry('movie.deleted', 'Dune'), 'Daniel Ruiz deleted the film Dune'],
    [entry('tariff.created', 'Student'), 'Daniel Ruiz created the tariff Student'],
    [entry('tariff.updated', 'Student'), 'Daniel Ruiz edited the tariff Student'],
    [entry('tariff.activated', 'Student'), 'Daniel Ruiz activated the tariff Student'],
    [entry('tariff.deactivated', 'Student'), 'Daniel Ruiz deactivated the tariff Student'],
    [entry('coupon.created', 'XMAS'), 'Daniel Ruiz created the coupon XMAS'],
    [entry('coupon.updated', 'XMAS'), 'Daniel Ruiz edited the coupon XMAS'],
    [entry('coupon.activated', 'XMAS'), 'Daniel Ruiz activated the coupon XMAS'],
    [entry('coupon.deactivated', 'XMAS'), 'Daniel Ruiz deactivated the coupon XMAS'],
    [
      entry('order.cancelled', 'A1B2C3D4', { seats: 2, amount: 17, whole: true }),
      'Daniel Ruiz cancelled order A1B2C3D4: 2 seats, €17.00 refunded',
    ],
    [
      entry('order.cancelled', 'A1B2C3D4', { seats: 1, amount: 8.5, whole: false }),
      'Daniel Ruiz cancelled 1 seat of order A1B2C3D4: €8.50 refunded',
    ],
    [
      entry('counter.sold', 'A1B2C3D4', { seats: 3, amount: 25.5, method: 'cash' }),
      'Daniel Ruiz sold 3 seats at the counter (order A1B2C3D4): €25.50 in cash',
    ],
    [
      entry('counter.sold', 'A1B2C3D4', { seats: 1, amount: 8.5, method: 'card' }),
      'Daniel Ruiz sold 1 seat at the counter (order A1B2C3D4): €8.50 by card',
    ],
    [
      entry('order.auto_cancelled', 'A1B2C3D4', { amount: 17 }, ''),
      'System cancelled order A1B2C3D4 because its confirmation email could not be delivered: €17.00 refunded',
    ],
    [
      entry('email.retried', 'A1B2C3D4', { to: 'ana@seatline.dev' }),
      'Daniel Ruiz retried the cancellation notice of order A1B2C3D4 to ana@seatline.dev',
    ],
  ]
  for (const [e, expected] of cases) expect(sentence(e)).toBe(expected)
})

test('account changes name the person and the roles, in both languages', () => {
  const cases: Array<[ActivityEntry, string, string]> = [
    [
      entry('user.created', 'Ana', { role: 'validator' }, 'Daniel'),
      'Daniel added Ana (Door staff)',
      'Daniel dio de alta a Ana (Control de acceso)',
    ],
    [
      entry('user.role_changed', 'Ana', { from: 'customer', to: 'admin' }, 'Daniel'),
      "Daniel changed Ana's role: Customer → Box office",
      'Daniel cambió el rol de Ana: Cliente → Taquilla',
    ],
    [
      entry('user.deactivated', 'Ana', {}, 'Daniel'),
      "Daniel deactivated Ana's account",
      'Daniel desactivó la cuenta de Ana',
    ],
    [
      entry('user.activated', 'Ana', {}, 'Daniel'),
      "Daniel reactivated Ana's account",
      'Daniel reactivó la cuenta de Ana',
    ],
  ]
  for (const [e, english, spanish] of cases) {
    expect(sentence(e)).toBe(english)
    expect(describeEntry(e, es, ZONE, 'es-ES')).toBe(spanish)
  }
})

test('a role code this build does not know is shown as logged', () => {
  expect(sentence(entry('user.created', 'Ana', { role: 'projectionist' }, 'Daniel'))).toBe(
    'Daniel added Ana (projectionist)',
  )
  expect(sentence(entry('user.role_changed', 'Ana', { from: 'constructor', to: 'toString' }, 'Daniel'))).toBe(
    "Daniel changed Ana's role: constructor → toString",
  )
})

test('an email address is never read as a role name', () => {
  expect(sentence(entry('email.retried', 'A1B2C3D4', { to: 'admin' }))).toContain('to admin')
})

test('account changes have their own kind in the filter', () => {
  expect(ACTIVITY_CATEGORIES).toContain('users')
  expect(t.activity.kinds.users).toBe('Users')
  expect(es.activity.kinds.users).toBe('Usuarios')
})

test('the system acts as "System"', () => {
  expect(sentence(entry('movie.created', 'Dune', {}, ''))).toBe('System created the film Dune')
})

test('an action code from the future gets a neutral sentence instead of crashing', () => {
  expect(sentence(entry('screening.moved', 'Dune'))).toBe('Daniel Ruiz: screening.moved Dune')
  expect(sentence(entry('wat', '', {}, ''))).toBe('System: wat')
})

test('a known action with missing data still reads without crashing', () => {
  expect(sentence(entry('screening.cancelled', 'Dune', {}))).toContain('Dune')
  expect(sentence(entry('order.cancelled', 'A1', {}))).toContain('A1')
})

test('a changed value reads "field: before → after"', () => {
  expect(describeChange({ field: 'title', before: 'Dune', after: 'Dune: Part Two' }, t)).toBe(
    'Title: Dune → Dune: Part Two',
  )
  expect(describeChange({ field: 'durationMinutes', before: 155, after: 166 }, t)).toBe('Duration (minutes): 155 → 166')
  expect(describeChange({ field: 'requiresProof', before: false, after: true }, t)).toBe('Requires proof: no → yes')
  expect(describeChange({ field: 'kind', before: 'Percent', after: 'Amount' }, t)).toBe(
    `Kind: ${t.coupons.kindPercent} → ${t.coupons.kindAmount}`,
  )
  expect(describeChange({ field: 'kind', before: 'Mystery', after: 'Amount' }, t)).toContain('Mystery →')
  expect(describeChange({ field: 'expiresOn', before: null, after: '2027-01-31' }, t)).toBe(
    'Expiry date: none → 2027-01-31',
  )
})

test('a redacted field says it changed, without values', () => {
  expect(describeChange({ field: 'synopsis', before: null, after: null }, t)).toBe('Changed the synopsis')
  expect(describeChange({ field: 'posterUrl', before: null, after: null }, t)).toBe('Changed the poster')
  expect(describeChange({ field: 'mystery', before: null, after: null }, t)).toBe('Changed mystery')
})

test('the default range is the last 30 cinema days ending today', () => {
  // 23:30 UTC on 18 December is already 19 December in Madrid.
  expect(activityRange(30, new Date('2026-12-18T23:30:00Z'))).toEqual({ from: '2026-11-20', to: '2026-12-19' })
  expect(activityRange(1, new Date('2026-12-19T10:00:00Z'))).toEqual({ from: '2026-12-19', to: '2026-12-19' })
})

test('the list asks the endpoint with the filters that are set and has its own query key', async () => {
  tokens.store({
    accessToken: 'admin-token',
    accessTokenExpiresAt: new Date(Date.now() + 3_600_000).toISOString(),
    refreshToken: 'r',
    refreshTokenExpiresAt: new Date(Date.now() + 86_400_000).toISOString(),
    user: { id: 'u', email: 'a@x.dev', displayName: 'A', roles: ['admin'] },
  })
  const fetchMock = vi.fn(async () => new Response(JSON.stringify({ entries: [], next: null, actors: [] })))
  vi.stubGlobal('fetch', fetchMock)

  await activityApi.list({ from: '2026-11-20', to: '2026-12-19' })
  await activityApi.list({ from: '2026-11-20', to: '2026-12-19', actor: 'system', category: 'orders', before: 'a+b' })

  const urls = fetchMock.mock.calls.map((call) => String((call as unknown[])[0]))
  expect(urls[0]).toMatch(/\/api\/admin\/activity\?from=2026-11-20&to=2026-12-19$/)
  expect(urls[1]).toMatch(/\?from=2026-11-20&to=2026-12-19&actor=system&category=orders&before=a%2Bb$/)
  expect(activityKeys.list({ from: 'a', to: 'b' })).not.toEqual(activityKeys.list({ from: 'a', to: 'b', actor: 'x' }))
})

test('hall changes read naturally in both languages, with the hall named in each', () => {
  const cases: Array<[ActivityEntry, string, string]> = [
    [
      entry('hall.created', 'Hall 4', { capacity: 104 }, 'Daniel'),
      'Daniel created Hall 4 (104 seats)',
      'Daniel creó Sala 4 (104 butacas)',
    ],
    [
      entry('hall.created', 'Dorada', { capacity: 1 }, 'Daniel'),
      'Daniel created the hall Dorada (1 seat)',
      'Daniel creó la sala Dorada (1 butaca)',
    ],
    [entry('hall.activated', 'Hall 4', { capacity: 8 }, 'Daniel'), 'Daniel activated Hall 4', 'Daniel activó Sala 4'],
    [
      entry('hall.deactivated', 'Hall 4', { capacity: 8 }, 'Daniel'),
      'Daniel deactivated Hall 4',
      'Daniel desactivó Sala 4',
    ],
    [
      entry('hall.deleted', 'Dorada', { capacity: 8 }, 'Daniel'),
      'Daniel deleted the hall Dorada (8 seats)',
      'Daniel eliminó la sala Dorada (8 butacas)',
    ],
    [
      entry('hall.updated', 'Dorada', { capacity: 8, fromName: 'Hall 4' }, 'Daniel'),
      'Daniel renamed Hall 4 to Dorada',
      'Daniel cambió el nombre de Sala 4 a Dorada',
    ],
    [
      entry('hall.updated', 'Hall 4', { capacity: 96, fromCapacity: 104 }, 'Daniel'),
      'Daniel changed the plan of Hall 4: 104 → 96 seats',
      'Daniel cambió el plano de Sala 4: 104 → 96 butacas',
    ],
    [
      entry('hall.updated', 'Hall 4', { capacity: 1, fromCapacity: 2, fromName: 'Dorada' }, 'Daniel'),
      'Daniel renamed the hall Dorada to Hall 4 and changed its plan: 2 → 1 seat',
      'Daniel cambió el nombre de la sala Dorada a Sala 4 y su plano: 2 → 1 butaca',
    ],
    [
      entry('hall.updated', 'Hall 4', { capacity: 8, planChanged: true }, 'Daniel'),
      'Daniel changed the plan of Hall 4',
      'Daniel cambió el plano de Sala 4',
    ],
    [
      entry('hall.updated', 'Dorada', { capacity: 8, planChanged: true, fromName: 'Hall 4' }, 'Daniel'),
      'Daniel renamed Hall 4 to Dorada and changed its plan',
      'Daniel cambió el nombre de Sala 4 a Dorada y su plano',
    ],
    [
      entry(
        'hall.updated',
        'Hall 4',
        { capacity: 96, fromCapacity: 104, planChanged: true, fromName: 'Dorada' },
        'Daniel',
      ),
      'Daniel renamed the hall Dorada to Hall 4 and changed its plan: 104 → 96 seats',
      'Daniel cambió el nombre de la sala Dorada a Sala 4 y su plano: 104 → 96 butacas',
    ],
    [
      entry('hall.updated', 'Hall 4', { capacity: 8 }, 'Daniel'),
      'Daniel changed the plan of Hall 4',
      'Daniel cambió el plano de Sala 4',
    ],
  ]
  for (const [e, english, spanish] of cases) {
    expect(sentence(e)).toBe(english)
    expect(describeEntry(e, es, ZONE, 'es-ES')).toBe(spanish)
  }
})

test('a name that already says hall or sala does not say it twice', () => {
  expect(sentence(entry('hall.activated', 'The Blue Hall'))).toBe('Daniel Ruiz activated The Blue Hall')
  expect(describeEntry(entry('hall.activated', 'Sala Azul'), es, ZONE, 'es-ES')).toBe('Daniel Ruiz activó Sala Azul')
  expect(sentence(entry('hall.activated', 'Marshall'))).toBe('Daniel Ruiz activated the hall Marshall')
})

test('hall entries with missing or odd data still read', () => {
  expect(sentence(entry('hall.created', 'Hall 4'))).toBe('Daniel Ruiz created Hall 4')
  expect(sentence(entry('hall.updated', 'Hall 4', { fromCapacity: 'x', fromName: 7, capacity: null }))).toBe(
    'Daniel Ruiz changed the plan of Hall 4',
  )
  expect(sentence(entry('hall.updated', 'Hall 4', { fromCapacity: 8 }))).toBe('Daniel Ruiz changed the plan of Hall 4')
  const noData = { ...entry('hall.deleted', 'Hall 4'), data: null as unknown as Record<string, unknown> }
  expect(sentence(noData)).toBe('Daniel Ruiz deleted Hall 4')
  expect(describeEntry(entry('hall.painted', 'Hall 4'), es, ZONE, 'es-ES')).toBe('Daniel Ruiz: hall.painted Sala 4')
})

test('halls have their own kind in the filter, after screenings', () => {
  expect(ACTIVITY_CATEGORIES.indexOf('halls')).toBe(ACTIVITY_CATEGORIES.indexOf('screenings') + 1)
  expect(t.activity.kinds.halls).toBe('Halls')
  expect(es.activity.kinds.halls).toBe('Salas')
})

describe('the door', () => {
  const lines = (e: ActivityEntry) => [sentence(e), describeEntry(e, es, ZONE)]
  const seat = { row: 'F', number: 12 }
  const scanned = { scannedAt: '2026-12-25T18:50:00Z', scannedBy: 'Sara' }

  test('has a kind of its own', () => {
    expect(ACTIVITY_CATEGORIES).toContain('door')
    expect([t.activity.kinds.door, es.activity.kinds.door]).toEqual(['Door', 'Puerta'])
  })

  test('let in twice: both times in cinema time, in order, and both people', () => {
    const twice = (usedAt: string) => entry('door.repeated', 'Dune', { ...seat, ...scanned, usedAt, usedBy: 'Marcos' })
    expect(lines(twice('2026-12-25T18:52:00Z'))).toEqual([
      'Dune, row F, seat 12: let in twice, on 25/12 at 19:50 by Sara and at 19:52 by Marcos',
      'Dune, fila F, butaca 12: entró dos veces, el 25/12 a las 19:50 (Sara) y a las 19:52 (Marcos)',
    ])
    expect(sentence(twice('2026-12-25T18:40:00Z'))).toContain('on 25/12 at 19:40 by Marcos and at 19:50 by Sara')
    expect(lines(twice('2026-12-25T23:10:00Z'))).toEqual([
      'Dune, row F, seat 12: let in twice, on 25/12 at 19:50 by Sara and on 26/12 at 00:10 by Marcos',
      'Dune, fila F, butaca 12: entró dos veces, el 25/12 a las 19:50 (Sara) y el 26/12 a las 00:10 (Marcos)',
    ])
  })

  test('let in although cancelled, with or without another entry', () => {
    const none = { usedAt: null, usedBy: null }
    expect(lines(entry('door.cancelled', 'Dune', { ...seat, ...scanned, ...none }))).toEqual([
      'Dune, row F, seat 12: let in although cancelled, on 25/12 at 19:50 by Sara',
      'Dune, fila F, butaca 12: entró con la entrada anulada, el 25/12 a las 19:50 (Sara)',
    ])
    const again = { usedAt: '2026-12-25T18:52:00Z', usedBy: null }
    expect(sentence(entry('door.cancelled', 'Dune', { ...seat, ...scanned, ...again }))).toContain(
      'at 19:50 by Sara and at 19:52 by someone',
    )
    // The API writes "?" when the phone gave no name.
    const unnamed = { ...scanned, scannedBy: '?' }
    expect(sentence(entry('door.cancelled', 'Dune', { ...seat, ...unnamed, ...none }))).toMatch(/19:50 by someone$/)
  })

  test('at another screening, with what is known of it', () => {
    const at = (scannedScreening: unknown) =>
      entry('door.cancelled', 'Dune', { ...seat, ...scanned, usedAt: null, usedBy: null, scannedScreening })
    expect(lines(at({ id: 's2', movieTitle: 'Alien', startsAt: '2026-12-25T21:30:00Z' }))).toEqual([
      'Dune, row F, seat 12: let in although cancelled, on 25/12 at 19:50 by Sara, at another screening (Alien, 25/12 22:30)',
      'Dune, fila F, butaca 12: entró con la entrada anulada, el 25/12 a las 19:50 (Sara), en otra sesión (Alien, 25/12 22:30)',
    ])
    expect(sentence(at({ id: 's2', movieTitle: null, startsAt: null }))).toMatch(/by Sara, at another screening$/)
  })

  test('sent for another person', () => {
    expect(lines(entry('door.sent_for', 'Sara', { count: 3 }, 'Marcos'))).toEqual([
      'Marcos sent 3 admissions made without a connection by Sara',
      'Marcos envió 3 entradas validadas sin conexión por Sara',
    ])
    expect(lines(entry('door.sent_for', '?', { count: 1 }, 'Marcos'))).toEqual([
      'Marcos sent 1 admission made without a connection by someone else',
      'Marcos envió 1 entrada validada sin conexión por otra persona',
    ])
  })
})
