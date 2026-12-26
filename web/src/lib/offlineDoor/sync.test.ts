import { afterEach, beforeEach, describe, expect, test, vi } from 'vitest'
import { ApiError, isNoAnswer } from '../api'
import { serverNow } from './decide'
import { memoryStore } from './memoryStore'
import type { DoorStore } from './store'
import { downloadList, SENDER_PATIENCE_MS, sendWaiting } from './sync'
import { at, dayList, iso, NIGHT, scan, screening } from './testKit'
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
    expect(tickets).toHaveBeenCalledWith(null, limit.mock.results[0].value)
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
    await store.noteUsed([scan(1, 'scan-1')])
    answer(await dayList({ asOf: iso('19:59') }))
    await download
    expect((await store.readList(at('19:59')))!.tickets[0]).toMatchObject({ status: 'Used', usedScanId: 'scan-1' })
  })

  test('after midnight it asks for the day in use, and for the new one when its last screening has ended', async () => {
    const late = screening(NIGHT, '23:00', '23:50', { endsAt: iso('01:10', '2026-12-26') })
    const days: Record<string, DoorTicketList> = {
      '2026-12-25': await dayList({ screenings: [late] }),
      '2026-12-26': await dayList({ date: '2026-12-26' }),
    }
    const asked: (string | null)[] = []
    const download = async (now: number) => {
      vi.useFakeTimers({ toFake: ['Date'], now })
      await downloadList(store, {
        tickets: async (date) => {
          asked.push(date)
          return {
            ...days[date ?? (now < at('00:00', '2026-12-26') ? '2026-12-25' : '2026-12-26')],
            asOf: new Date(now).toISOString(),
          }
        },
      })
      return (await store.readList(at('19:45')))!.date
    }
    expect(await download(at('23:59'))).toBe('2026-12-25')
    expect(await download(at('01:09', '2026-12-26'))).toBe('2026-12-25')
    expect(await download(at('01:10', '2026-12-26'))).toBe('2026-12-26')
    expect(asked).toEqual([null, '2026-12-25', null])
  })

  test.each([
    ['the phone was suspended', 31_000],
    ['its clock was put back', -3_600_000],
  ])('a list that arrives when %s is thrown away, as no answer', async (_, passed) => {
    vi.useFakeTimers({ toFake: ['Date'], now: at('19:42') })
    const tickets = async () => {
      vi.setSystemTime(at('19:42') + passed)
      return dayList()
    }
    const failure: unknown = await downloadList(store, { tickets }).catch((e: unknown) => e)
    expect(isNoAnswer(failure)).toBe(true)
    expect(await store.readList(at('19:45'))).toBeNull()
  })

  test('a failed download keeps the list there was', async () => {
    await downloadList(store, { tickets: () => dayList() })
    await expect(downloadList(store, { tickets: () => Promise.reject(new ApiError(500, '')) })).rejects.toThrow()
    expect((await store.readList(at('19:45')))!.asOf).toBe(iso('19:42'))
  })
})

describe('sendWaiting', () => {
  const admitMany = async (count: number) => {
    for (let n = 1; n <= count; n++) {
      const { id, code, screeningId } = scan(n, `scan-${n}`)
      await store.scanIdFor(code, screeningId, { known: id })
      await store.admit(scan(n, id))
    }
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

  test('a sender that was suspended with the turn does not stop the others for ever, and its late answer adds nothing', async () => {
    vi.useFakeTimers({ toFake: ['performance'] })
    await admitMany(1)
    const answers: (() => void)[] = []
    const sendOfflineScans = vi.fn(
      (scans: OfflineScan[]) =>
        new Promise<OfflineScanResult[]>((resolve) => {
          answers.push(() => resolve(scans.map((s) => ({ ...resultOf(s), result: 'Repeated' as const }))))
        }),
    )
    const nothing = { results: [], error: null }
    const suspended = sendWaiting(store, { sendOfflineScans })
    await vi.waitFor(() => expect(answers).toHaveLength(1))
    expect(await sendWaiting(store, { sendOfflineScans })).toEqual(nothing)
    vi.advanceTimersByTime(SENDER_PATIENCE_MS - 1)
    expect(await sendWaiting(store, { sendOfflineScans })).toEqual(nothing)
    vi.advanceTimersByTime(1)
    const other = sendWaiting(store, { sendOfflineScans })
    await vi.waitFor(() => expect(answers).toHaveLength(2))
    // The same scan with the same id, which the server answers in the same way.
    expect(sendOfflineScans.mock.calls[1][0]).toEqual(sendOfflineScans.mock.calls[0][0])
    answers[1]()
    expect((await other).results).toHaveLength(1)
    await store.closeConflict('scan-1')

    answers[0]()
    expect((await suspended).error).toBeNull()
    expect(await store.conflicts()).toEqual([])
    expect(await store.waiting()).toEqual([])
    expect(sendOfflineScans).toHaveBeenCalledTimes(2)
  })

  test('a long sending of slow groups is never taken for a suspended one', async () => {
    vi.useFakeTimers({ toFake: ['performance'] })
    await admitMany(801)
    const answers: (() => void)[] = []
    const slow = vi.fn(
      (scans: OfflineScan[]) =>
        new Promise<OfflineScanResult[]>((resolve) => answers.push(() => resolve(scans.map(resultOf)))),
    )
    const sending = sendWaiting(store, { sendOfflineScans: slow })
    const other = vi.fn(async (scans: OfflineScan[]) => scans.map(resultOf))
    // Another tab: its own copy of the module, with the same locks.
    vi.resetModules()
    const otherTab = await import('./sync')
    for (let group = 1; group <= 5; group++) {
      await vi.waitFor(() => expect(answers).toHaveLength(group))
      for (let i = 0; i < 3; i++) {
        await otherTab.sendWaiting(store, { sendOfflineScans: other })
        vi.advanceTimersByTime(9_000)
      }
      answers[group - 1]()
    }
    expect((await sending).results).toHaveLength(801)
    expect(other).not.toHaveBeenCalled()
  })
})
