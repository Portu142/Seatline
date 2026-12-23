import { afterEach, describe, expect, test, vi } from 'vitest'
import { t } from '../i18n'
import { ApiError } from './api'
import { formatAccountDate, formatLastSeen, staffSchema, userRefusal, usersApi } from './users'

const valid = { displayName: 'Ana García', email: 'ana@cine.es', password: 'Secreta1', role: 'validator' as const }
const messages = (input: object) =>
  staffSchema.safeParse({ ...valid, ...input }).error?.issues.map((issue) => issue.message) ?? []

describe('staffSchema', () => {
  test('accepts a complete staff account and trims the name and email, never the password', () => {
    expect(
      staffSchema.parse({ ...valid, displayName: '  Ana ', email: ' ana@cine.es ', password: ' Secreta1 ' }),
    ).toEqual({
      ...valid,
      displayName: 'Ana',
      email: 'ana@cine.es',
      password: ' Secreta1 ',
    })
  })

  test.each(['alllowercase1', 'ALLUPPERCASE1', 'NoDigitsHere', 'Short1a', `Aa1${'x'.repeat(126)}`])(
    'refuses the password %s',
    (password) => {
      expect(messages({ password })).toEqual([t.staffForm.errors.password])
    },
  )

  test('refuses a short or long name, a bad email and the customer role', () => {
    expect(messages({ displayName: ' A ' })).toEqual([t.staffForm.errors.name])
    expect(messages({ displayName: 'x'.repeat(81) })).toEqual([t.staffForm.errors.name])
    expect(messages({ email: 'ana' })).toEqual([t.staffForm.errors.email])
    expect(messages({ role: 'customer' })).toEqual([t.staffForm.errors.role])
  })
})

describe('userRefusal', () => {
  test('reads the three reasons of a 409 and nothing else', () => {
    for (const reason of ['own_account', 'demo_account', 'email_taken']) {
      expect(userRefusal(new ApiError(409, 'no', { reason }))).toBe(reason)
    }
    expect(userRefusal(new ApiError(409, 'no', { reason: 'other' }))).toBeNull()
    expect(userRefusal(new ApiError(400, 'no', { reason: 'email_taken' }))).toBeNull()
    expect(userRefusal(new TypeError('offline'))).toBeNull()
  })
})

describe('account dates', () => {
  test('are shown on the cinema clock (Europe/Madrid), with the year', () => {
    // 23:30 UTC on New Year's Eve is already 1 January in Madrid.
    expect(formatAccountDate('2026-12-31T23:30:00Z')).toBe('1 Jan 2027')
    expect(formatLastSeen('2026-07-01T10:05:00Z')).toBe('1 Jul 2026, 12:05')
  })

  test('an account that never signed in says so', () => {
    expect(formatLastSeen(null)).toBe('Never')
  })
})

describe('usersApi', () => {
  afterEach(() => vi.unstubAllGlobals())

  async function sent(call: () => Promise<unknown>) {
    const fetchMock = vi.fn().mockResolvedValue(new Response('{}', { status: 200 }))
    vi.stubGlobal('fetch', fetchMock)
    await call()
    const [url, init] = fetchMock.mock.calls[0] as [string, RequestInit]
    return { path: url.replace(/^https?:\/\/[^/]+/, ''), method: init.method ?? 'GET', body: init.body }
  }

  test('lists with the page and only the filters that are set', async () => {
    expect((await sent(() => usersApi.list({ search: '', role: '', page: 1 }))).path).toBe('/api/admin/users?page=1')
    expect((await sent(() => usersApi.list({ search: 'a&b %', role: 'admin', page: 2 }))).path).toBe(
      '/api/admin/users?search=a%26b+%25&role=admin&page=2',
    )
  })

  test('creates, changes the role, deactivates and activates', async () => {
    expect(await sent(() => usersApi.create(valid))).toEqual({
      path: '/api/admin/users',
      method: 'POST',
      body: JSON.stringify(valid),
    })
    expect(await sent(() => usersApi.changeRole('u1', 'admin'))).toEqual({
      path: '/api/admin/users/u1/role',
      method: 'PUT',
      body: '{"role":"admin"}',
    })
    expect(await sent(() => usersApi.deactivate('u1'))).toMatchObject({
      path: '/api/admin/users/u1/deactivate',
      method: 'POST',
    })
    expect(await sent(() => usersApi.activate('u1'))).toMatchObject({
      path: '/api/admin/users/u1/activate',
      method: 'POST',
    })
  })
})
