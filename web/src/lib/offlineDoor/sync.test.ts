import { afterEach, beforeEach, describe, expect, test, vi } from 'vitest'
import { ApiError } from '../api'
import { serverNow } from './decide'
import { memoryStore } from './memoryStore'
import type { DoorStore } from './store'
import { downloadList, sendWaiting } from './sync'
import { at, dayList, iso, scan } from './testKit'
import type { DoorTicketList, OfflineScan, OfflineScanResult } from './types'

const resultOf = ({ id, scannedAt }: OfflineScan): OfflineScanResult => ({
  id,
  result: 'Admitted',
  ticket: null,
  movieTitle: null,
  scannedAt,
  scannedBy: 'Sara',
  usedAt: null,
  usedBy: null,
})
const idsOf = (scans: { id: string }[]) => scans.map((s) => s.id)

let store: DoorStore
beforeEach(() => {
  store = memoryStore()
})
afterEach(() => {
  vi.useRealTimers()
  vi.restoreAllMocks()
  vi.unstubAllGlobals()
})

describe('downloadList', () => {
  test.each([
    ['right', 0],
    ['an hour ahead', 3_600_000],
    ['an hour behind', -3_600_000],
  ])('with the clock %s it notes the difference with the server, from the middle of the wait', async (_, wrong) => {
    vi.useFakeTimers({ toFake: ['Date'], now: at('19:42') + wrong - 1_000 })
    const limit = vi.spyOn(AbortSignal, 'timeout')
    const tickets = vi.fn(async () => {
      vi.setSystemTime(at('19:42') + wrong + 1_000)
      return dayList({ asOf: iso('19:42') })
    })
    await downloadList(store, { tickets })
    expect(limit).toHaveBeenCalledWith(30_000)
    expect(tickets).toHaveBeenCalledWith(limit.mock.results[0].value)
    const stored = (await store.readList())!
    expect(stored.clockOffset + wrong).toBe(0)
    expect(serverNow(stored, at('20:00') + wrong)).toBe(at('20:00'))
  })

  test('a list asked for before an admission and arriving after it does not free the ticket', async () => {
    let answer!: (list: DoorTicketList) => void
    const waiting = new Promise<DoorTicketList>((resolve) => {
      answer = resolve
    })
    const tickets = vi.fn(() => waiting)
    const download = downloadList(store, { tickets })
    await vi.waitFor(() => expect(tickets).toHaveBeenCalled())
    await store.markUsed(scan(1, 'scan-1'))
    answer(await dayList({ asOf: iso('19:59') }))
    await download
    expect((await store.readList(at('19:59')))!.tickets[0]).toMatchObject({ status: 'Used', usedScanId: 'scan-1' })
  })

  test('a failed download keeps the list there was', async () => {
    await downloadList(store, { tickets: () => dayList() })
    await expect(downloadList(store, { tickets: () => Promise.reject(new ApiError(500, '')) })).rejects.toThrow()
    expect((await store.readList(at('19:45')))!.asOf).toBe(iso('19:42'))
  })
})

describe('sendWaiting', () => {
  const admitMany = async (count: number) => {
    for (let n = 1; n <= count; n++) await store.admit(scan(n, `scan-${n}`))
  }

  test('nothing waiting: nothing is sent', async () => {
    const sendOfflineScans = vi.fn()
    expect(await sendWaiting(store, { sendOfflineScans })).toEqual({ results: [], error: null })
    expect(sendOfflineScans).not.toHaveBeenCalled()
  })

  test('in order, in groups of 200, each with its limit of 30 seconds', async () => {
    await admitMany(401)
    const limit = vi.spyOn(AbortSignal, 'timeout')
    const sendOfflineScans = vi.fn(async (scans: OfflineScan[], _signal?: AbortSignal) => scans.map(resultOf))
    const { results, error } = await sendWaiting(store, { sendOfflineScans })
    expect(error).toBeNull()
    expect(sendOfflineScans.mock.calls.map(([scans]) => scans.length)).toEqual([200, 200, 1])
    const inOrder = Array.from({ length: 401 }, (_, i) => `scan-${i + 1}`)
    expect(sendOfflineScans.mock.calls.flatMap(([scans]) => idsOf(scans))).toEqual(inOrder)
    expect(idsOf(results)).toEqual(inOrder)
    expect(limit.mock.calls).toEqual([[30_000], [30_000], [30_000]])
    expect(sendOfflineScans.mock.calls[0][1]).toBe(limit.mock.results[0].value)
    expect(await store.waiting()).toEqual([])
  })

  test.each([400, 401, 403, 429, 500])('an answer of %d for the whole sending keeps them all', async (status) => {
    await admitMany(3)
    const failure = new ApiError(status, '')
    const sendOfflineScans = vi.fn().mockRejectedValue(failure)
    expect(await sendWaiting(store, { sendOfflineScans })).toEqual({ results: [], error: failure })
    expect(sendOfflineScans).toHaveBeenCalledTimes(1)
    expect(idsOf(await store.waiting())).toEqual(['scan-1', 'scan-2', 'scan-3'])
  })

  test('without an answer they stay, and the groups already answered are not lost to the door', async () => {
    await admitMany(201)
    const failure = new TypeError('Failed to fetch')
    const sendOfflineScans = vi
      .fn()
      .mockImplementationOnce(async (scans: OfflineScan[]) => scans.map(resultOf))
      .mockRejectedValueOnce(failure)
    const { results, error } = await sendWaiting(store, { sendOfflineScans })
    expect(results).toHaveLength(200)
    expect(error).toBe(failure)
    expect(idsOf(await store.waiting())).toEqual(['scan-201'])
  })

  test('a scan without a result stays and is not sent again at once, only in the next sending', async () => {
    await admitMany(3)
    const sendOfflineScans = vi.fn(async (scans: OfflineScan[]) =>
      scans
        .filter((s) => s.id !== 'scan-2')
        .map(resultOf)
        .reverse(),
    )
    const { results, error } = await sendWaiting(store, { sendOfflineScans })
    expect(error).toBeNull()
    expect(idsOf(results)).toEqual(['scan-3', 'scan-1'])
    expect(sendOfflineScans).toHaveBeenCalledTimes(1)
    expect(idsOf(await store.waiting())).toEqual(['scan-2'])
    await sendWaiting(store, { sendOfflineScans })
    expect(idsOf(sendOfflineScans.mock.calls[1][0])).toEqual(['scan-2'])
  })

  test('results that could not be noted are not given: they will come again', async () => {
    await admitMany(1)
    const failure = new Error('no space')
    vi.spyOn(store, 'settle').mockRejectedValueOnce(failure)
    const sendOfflineScans = vi.fn(async (scans: OfflineScan[]) => scans.map(resultOf))
    expect(await sendWaiting(store, { sendOfflineScans })).toEqual({ results: [], error: failure })
    expect((await sendWaiting(store, { sendOfflineScans })).results).toHaveLength(1)
  })

  test.each([
    ['with Web Locks', null],
    ['without them, inside a tab', { language: 'en', languages: ['en'] }],
  ])('%s, one sender at a time', async (_, navigator) => {
    if (navigator) vi.stubGlobal('navigator', navigator)
    await admitMany(1)
    let answer!: () => void
    const sendOfflineScans = vi.fn(
      (scans: OfflineScan[]) =>
        new Promise<OfflineScanResult[]>((resolve) => {
          answer = () => resolve(scans.map(resultOf))
        }),
    )
    const first = sendWaiting(store, { sendOfflineScans })
    await vi.waitFor(() => expect(sendOfflineScans).toHaveBeenCalled())
    expect(await sendWaiting(store, { sendOfflineScans })).toEqual({ results: [], error: null })
    answer()
    expect((await first).results).toHaveLength(1)
    expect(sendOfflineScans).toHaveBeenCalledTimes(1)
  })
})
