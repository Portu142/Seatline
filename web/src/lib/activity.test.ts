// @vitest-environment jsdom
import { afterEach, expect, test, vi } from 'vitest'
import { t } from '../i18n'
import { tokens } from './api'
import { activityApi, activityKeys, activityRange, describeChange, describeEntry, type ActivityEntry } from './activity'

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

test('the screening start is shown in cinema time across the DST change', () => {
  // 22:30 UTC on 28 March 2026 is 23:30 in Madrid (CET); 22:30 UTC on 1 April is 00:30 on 2 April (CEST).
  const winter = entry('screening.created', 'Dune', { startsAt: '2026-03-28T22:30:00Z', auditorium: 'Hall 1' })
  const summer = entry('screening.created', 'Dune', { startsAt: '2026-04-01T22:30:00Z', auditorium: 'Hall 1' })
  expect(sentence(winter)).toBe('Daniel Ruiz scheduled the 28/03 23:30 screening of Dune in Hall 1')
  expect(sentence(summer)).toBe('Daniel Ruiz scheduled the 02/04 00:30 screening of Dune in Hall 1')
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
