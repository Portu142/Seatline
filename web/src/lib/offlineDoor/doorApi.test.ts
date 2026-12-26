import { afterEach, expect, test, vi } from 'vitest'
import { doorApi } from '../door'
import { scan } from './testKit'

afterEach(() => void vi.unstubAllGlobals())

function answering(body: unknown) {
  const fetch = vi.fn(async (_url: string, _init: RequestInit) => new Response(JSON.stringify(body)))
  vi.stubGlobal('fetch', fetch)
  return () => {
    const [url, init] = fetch.mock.calls[0]
    const { pathname, search } = new URL(url)
    return {
      path: pathname + search,
      method: init.method ?? 'GET',
      body: typeof init.body === 'string' ? (JSON.parse(init.body) as unknown) : undefined,
      signal: init.signal,
    }
  }
}
const { signal } = new AbortController()

test('a check carries the id of its scan', async () => {
  const sent = answering({ result: 'Valid' })
  await doorApi.validate('screening', 'SL1.code', 'scan-1', signal)
  expect(sent()).toEqual({
    path: '/api/door/validate',
    method: 'POST',
    body: { screeningId: 'screening', code: 'SL1.code', scanId: 'scan-1' },
    signal,
  })
})

test('the list is asked for without a day: the clock of the phone may be wrong', async () => {
  const sent = answering({ tickets: [] })
  expect(await doorApi.tickets(null, signal)).toEqual({ tickets: [] })
  expect(sent()).toEqual({ path: '/api/door/tickets', method: 'GET', body: undefined, signal })
})

test('after midnight it is asked for with the day of the list in use', async () => {
  const sent = answering({ tickets: [] })
  await doorApi.tickets('2026-12-25', signal)
  expect(sent()).toMatchObject({ path: '/api/door/tickets?date=2026-12-25', signal })
})

test('the waiting admissions are sent as they are stored', async () => {
  const sent = answering([])
  await doorApi.sendOfflineScans([scan(1, 'scan-1')], signal)
  expect(sent()).toEqual({ path: '/api/door/offline-scans', method: 'POST', body: [scan(1, 'scan-1')], signal })
})
