// @vitest-environment jsdom
import { QueryClient } from '@tanstack/react-query'
import { afterEach, beforeEach, describe, expect, test, vi } from 'vitest'
import { t } from '../i18n'
import { activityKeys } from './activity'
import { ApiError, tokens } from './api'
import { queryKeys } from './catalog'
import { freeHallName, hallQueryKeys, hallRefusal, hallsApi, invalidateHalls, seatsOf } from './halls'

beforeEach(() => {
  vi.spyOn(console, 'error').mockImplementation(() => {})
})
afterEach(() => {
  vi.unstubAllGlobals()
  vi.restoreAllMocks()
})

const names = (plan: string[]) => seatsOf(plan).map((seat) => seat.row + seat.number)

describe('seatsOf names the seats as the server does', () => {
  test('numbers skip gaps', () => {
    expect(seatsOf(['SS_SS'])).toEqual([
      { id: 'A1', row: 'A', number: 1, line: 0, column: 0, kind: 'Standard' },
      { id: 'A2', row: 'A', number: 2, line: 0, column: 1, kind: 'Standard' },
      { id: 'A3', row: 'A', number: 3, line: 0, column: 3, kind: 'Standard' },
      { id: 'A4', row: 'A', number: 4, line: 0, column: 4, kind: 'Standard' },
    ])
  })

  test('an empty line takes no letter', () => {
    const seats = seatsOf(['SS', '__', 'SA'])
    expect(names(['SS', '__', 'SA'])).toEqual(['A1', 'A2', 'B1', 'B2'])
    expect(seats[3]).toEqual({ id: 'B2', row: 'B', number: 2, line: 2, column: 1, kind: 'Accessible' })
  })

  test('empty lines and columns around the plan change no name, and seats keep the cell they are drawn in', () => {
    expect(names(['____', '_SS_', '____'])).toEqual(['A1', 'A2'])
    expect(seatsOf(['____', '_SS_', '____']).map(({ line, column }) => [line, column])).toEqual([
      [1, 1],
      [1, 2],
    ])
  })

  test('the largest hall ends at T20', () => {
    const seats = seatsOf(Array<string>(20).fill('S'.repeat(20)))
    expect(seats).toHaveLength(400)
    expect(seats[399]).toMatchObject({ row: 'T', number: 20 })
  })

  test('Hall 1 has its 200 seats around the aisle, four of them accessible', () => {
    const seats = seatsOf([...Array<string>(9).fill('SSSSSSSSSS_SSSSSSSSSS'), 'AASSSSSSSS_SSSSSSSSAA'])
    expect(seats).toHaveLength(200)
    expect(seats.filter((seat) => seat.kind === 'Accessible').map((seat) => seat.id)).toEqual([
      'J1',
      'J2',
      'J19',
      'J20',
    ])
    expect(seats.some((seat) => seat.column === 10)).toBe(false)
  })

  test('a plan without seats has none', () => {
    expect(seatsOf([])).toEqual([])
    expect(seatsOf(['__'])).toEqual([])
  })
})

describe('freeHallName', () => {
  const halls = (...list: string[]) => list.map((name) => ({ name }))

  test('takes the first number that is free, as the API stores it', () => {
    expect(freeHallName(halls('Hall 1', 'Hall 2', 'Hall 4'))).toBe('Hall 3')
    expect(freeHallName(halls('Hall 2', 'Hall 1', 'Hall 3'))).toBe('Hall 4')
    expect(freeHallName([])).toBe('Hall 1')
  })

  test('a hall with a name of its own takes no number', () => {
    expect(freeHallName(halls('Hall Dorada', 'Hall 1'))).toBe('Hall 2')
  })
})

describe('hallRefusal', () => {
  const refused = (reason: unknown) => hallRefusal(new ApiError(409, 'English for developers', { reason }))

  test('each reason has its text', () => {
    expect(refused('name_taken')).toBe('Another hall already has this name.')
    expect(refused('has_screenings')).toBe(
      'This hall has or had screenings, so its plan cannot change and it cannot be deleted. You can deactivate it.',
    )
    expect(refused('has_upcoming_screenings')).toBe(
      'This hall has upcoming screenings, so its name cannot change until they are over.',
    )
    expect(refused('last_active')).toBe('The cinema needs at least one active hall.')
    expect(refused('too_many')).toBe('The cinema already has 20 halls, the maximum.')
  })

  test('a hall that is gone says so', () => {
    expect(hallRefusal(new ApiError(404, 'Hall not found.', { title: 'Hall not found.' }))).toBe(
      'This hall no longer exists.',
    )
  })

  test('any other failure gets a general message, never the text of the API', () => {
    expect(refused('constructor')).toBe(t.errors.generic)
    expect(refused(undefined)).toBe(t.errors.generic)
    expect(hallRefusal(new ApiError(500, 'boom'))).toBe(t.errors.server)
    expect(hallRefusal(new TypeError('Failed to fetch'))).toBe(t.errors.offline)
  })
})

test('hallsApi calls the routes of the box office', async () => {
  tokens.store({
    accessToken: 'admin-token',
    accessTokenExpiresAt: new Date(Date.now() + 3_600_000).toISOString(),
    refreshToken: 'r',
    refreshTokenExpiresAt: new Date(Date.now() + 86_400_000).toISOString(),
    user: { id: 'u', email: 'a@x.dev', displayName: 'A', roles: ['admin'] },
  })
  const fetchMock = vi.fn(async (_url: string, init: RequestInit) =>
    init.method === 'DELETE' ? new Response(null, { status: 204 }) : new Response('{}'),
  )
  vi.stubGlobal('fetch', fetchMock)
  const input = { name: 'Hall 4', plan: ['SS'] }

  await hallsApi.list()
  await hallsApi.get('h1')
  await hallsApi.create(input)
  await hallsApi.update('h1', input)
  await hallsApi.activate('h1')
  await hallsApi.deactivate('h1')
  await hallsApi.remove('h1')

  const calls = fetchMock.mock.calls.map(([url, init]) => [
    init.method ?? 'GET',
    url.slice(url.indexOf('/api')),
    init.body,
  ])
  expect(calls).toEqual([
    ['GET', '/api/admin/auditoriums', undefined],
    ['GET', '/api/admin/auditoriums/h1', undefined],
    ['POST', '/api/admin/auditoriums', JSON.stringify(input)],
    ['PUT', '/api/admin/auditoriums/h1', JSON.stringify(input)],
    ['POST', '/api/admin/auditoriums/h1/activate', undefined],
    ['POST', '/api/admin/auditoriums/h1/deactivate', undefined],
    ['DELETE', '/api/admin/auditoriums/h1', undefined],
  ])
})

test('a change makes everything that shows halls be read again', async () => {
  const client = new QueryClient()
  const keys = [
    hallQueryKeys.list,
    hallQueryKeys.detail('h1'),
    queryKeys.auditoriums,
    queryKeys.adminScreenings('2026-12-23'),
    queryKeys.adminScreenings('2026-12-24'),
    activityKeys.list({ from: '2026-12-01', to: '2026-12-23' }),
  ]
  for (const key of keys) client.setQueryData(key, [])
  client.setQueryData(queryKeys.movies, [])
  await invalidateHalls(client)
  for (const key of keys) expect(client.getQueryState(key)?.isInvalidated, String(key)).toBe(true)
  expect(client.getQueryState(queryKeys.movies)?.isInvalidated).toBe(false)
})
