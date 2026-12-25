import { afterEach, beforeEach, describe, expect, test, vi } from 'vitest'
import { ApiError } from '../api'
import type { TicketVerdict } from '../door'
import { checkOffline, checkOnline } from './check'
import { memoryStore } from './memoryStore'
import type { DoorStore } from './store'
import { at, codeOf, dayList, EVENING, iso, scan, ticket } from './testKit'
import { DoorStoreError } from './types'

const staff = { id: 'sara-id', displayName: 'Sara' }
const NOW = at('19:50')
const check = (n: number) => ({ code: ` ${codeOf(n)} `, screeningId: EVENING, staff })
const verdict = (result: TicketVerdict['result']): TicketVerdict => ({
  result,
  reason: null,
  ticket: { id: 'seat', row: 'A', number: 1 },
  usedAt: null,
  usedBy: null,
  otherScreening: null,
})
const noAnswer = () => new TypeError('Failed to fetch')

/** The API, answering in order; `ids` are the scan ids it was asked with. */
function server(...answers: (TicketVerdict | Error)[]) {
  const ids: string[] = []
  const validate = vi.fn(async (_screening: string, _code: string, scanId: string, _signal?: AbortSignal) => {
    ids.push(scanId)
    const answer = answers.shift()!
    if (answer instanceof Error) throw answer
    return answer
  })
  return { validate, ids }
}

function brokenStore(): DoorStore {
  const fail = async () => {
    throw new DoorStoreError('no space')
  }
  return new Proxy({} as DoorStore, { get: () => fail })
}

let store: DoorStore
beforeEach(async () => {
  store = memoryStore()
  await store.saveList(await dayList(), 0, await store.beginList())
  vi.spyOn(console, 'warn').mockImplementation(() => {})
})
afterEach(() => void vi.restoreAllMocks())

describe('checkOnline', () => {
  test('asks with the trimmed code, the stored id and a limit of 4 seconds', async () => {
    const limit = vi.spyOn(AbortSignal, 'timeout')
    const api = server(noAnswer())
    await expect(checkOnline(store, api, check(1), NOW)).rejects.toThrow('Failed to fetch')
    expect(limit).toHaveBeenCalledWith(4_000)
    const id = await store.scanIdFor(codeOf(1), EVENING)
    expect(api.validate).toHaveBeenCalledWith(EVENING, codeOf(1), id, limit.mock.results[0].value)
  })

  test.each([
    ['no connection', noAnswer()],
    ['a server error', new ApiError(500, '')],
    ['too many requests', new ApiError(429, '')],
    ['a lost session', new ApiError(401, '')],
    ['a screening that is gone', new ApiError(404, '')],
  ])('after %s the same id is used again, until there is a verdict', async (_, failure) => {
    const api = server(failure, verdict('Valid'), verdict('AlreadyUsed'), verdict('AlreadyUsed'))
    await expect(checkOnline(store, api, check(1), NOW)).rejects.toBe(failure)
    for (let i = 0; i < 3; i++) await checkOnline(store, api, check(1), NOW)
    expect(api.ids[1]).toBe(api.ids[0])
    expect(new Set(api.ids).size).toBe(3)
  })

  test('valid: the ticket is used on this phone too, so a cut right after does not forget it', async () => {
    expect(await checkOnline(store, server(verdict('Valid')), check(1), NOW)).toEqual(verdict('Valid'))
    expect(await checkOffline(store, check(1), NOW)).toMatchObject({
      result: 'AlreadyUsed',
      usedAt: iso('19:50'),
      usedBy: 'Sara',
    })
    expect(await store.waiting()).toEqual([])
  })

  test('two tabs asking at once with the same ticket: one lets the person in', async () => {
    const api = server(verdict('Valid'), verdict('Valid'))
    const both = [checkOnline(store, api, check(1), NOW), checkOnline(store, api, check(1), NOW)]
    const results = (await Promise.all(both)).map((v) => v.result)
    expect(results.sort()).toEqual(['AlreadyUsed', 'Valid'])
  })

  test('a phone that cannot store still checks online, and repeats a lost check with its id', async () => {
    const api = server(noAnswer(), verdict('Valid'), verdict('AlreadyUsed'))
    await expect(checkOnline(brokenStore(), api, check(2), NOW)).rejects.toThrow('Failed to fetch')
    expect(await checkOnline(brokenStore(), api, check(2), NOW)).toEqual(verdict('Valid'))
    await checkOnline(brokenStore(), api, check(2), NOW)
    expect(api.ids[1]).toBe(api.ids[0])
    expect(api.ids[2]).not.toBe(api.ids[0])
  })

  test('an admission that could not be noted does not lend its id to the next person', async () => {
    const markUsed = vi.spyOn(store, 'markUsed').mockRejectedValueOnce(new DoorStoreError('no space'))
    const api = server(verdict('Valid'), verdict('AlreadyUsed'))
    expect(await checkOnline(store, api, check(1), NOW)).toEqual(verdict('Valid'))
    expect(markUsed).toHaveBeenCalled()
    await checkOnline(store, api, check(1), NOW)
    expect(api.ids[1]).not.toBe(api.ids[0])
  })
})

describe('checkOffline', () => {
  test('without a list it does not decide', async () => {
    expect(await checkOffline(memoryStore(), check(1), NOW)).toBeNull()
  })

  test('valid once: stored with the time of the server and who scanned it, then already used', async () => {
    await store.saveList(await dayList(), -3_600_000, await store.beginList())
    const phoneClock = NOW + 3_600_000
    expect(await checkOffline(store, check(1), phoneClock)).toMatchObject({ result: 'Valid' })
    const [waiting] = await store.waiting()
    expect(waiting).toEqual(scan(1, waiting.id, { scannedAt: iso('19:50') }))
    expect(await checkOffline(store, check(1), phoneClock)).toMatchObject({
      result: 'AlreadyUsed',
      reason: null,
      ticket: { id: 'seat-1' },
      usedAt: iso('19:50'),
      usedBy: 'Sara',
    })
    expect(await store.waiting()).toHaveLength(1)
  })

  test('two tabs at once: one lets the person in', async () => {
    const results = await Promise.all([checkOffline(store, check(1), NOW), checkOffline(store, check(1), NOW)])
    expect(results.map((v) => v!.result).sort()).toEqual(['AlreadyUsed', 'Valid'])
    expect(await store.waiting()).toHaveLength(1)
  })

  test('an admission that cannot be stored is an error, never valid', async () => {
    vi.spyOn(store, 'admit').mockRejectedValue(new DoorStoreError('no space'))
    await expect(checkOffline(store, check(1), NOW)).rejects.toBeInstanceOf(DoorStoreError)
  })

  test('the lost answer had admitted: the phone sends that same scan, and a copy does not get in', async () => {
    const api = server(noAnswer())
    await checkOnline(store, api, check(1), NOW).catch(() => undefined)
    expect(await checkOffline(store, check(1), NOW)).toMatchObject({ result: 'Valid' })
    expect((await store.waiting()).map((s) => s.id)).toEqual(api.ids)
    expect(await checkOffline(store, check(1), NOW)).toMatchObject({ result: 'AlreadyUsed' })
  })

  test('a list that shows the scan of the lost answer as used does not turn the person away', async () => {
    const api = server(noAnswer())
    await checkOnline(store, api, check(1), NOW).catch(() => undefined)
    const entry = { status: 'Used', usedAt: iso('19:50'), usedBy: 'Sara', usedScanId: api.ids[0] } as const
    await store.saveList(await dayList({ tickets: [await ticket(1, entry)] }), 0, await store.beginList())
    expect(await checkOffline(store, check(1), NOW)).toMatchObject({ result: 'Valid' })
    expect(await checkOffline(store, check(1), NOW)).toMatchObject({ result: 'AlreadyUsed' })
  })

  test('what is not valid stores nothing', async () => {
    expect(await checkOffline(store, { ...check(1), code: 'hello' }, NOW)).toMatchObject({ reason: 'forged' })
    expect(await checkOffline(store, check(3), NOW)).toMatchObject({ reason: 'other_screening' })
    expect(await store.waiting()).toEqual([])
  })
})
