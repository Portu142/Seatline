import { act, type ReactNode } from 'react'
import { MemoryRouter } from 'react-router'
import { afterEach, beforeEach, expect, test, vi } from 'vitest'
import { AuthContext } from '../auth/context'
import { Layout } from '../components/Layout'
import { ApiError, type Role, type User } from '../lib/api'
import { t } from '../i18n'
import { formatTime } from '../lib/dates'
import { doorApi, type TicketVerdict } from '../lib/door'
import { hintWaiting } from '../lib/offlineDoor/marks'
import { memoryStore } from '../lib/offlineDoor/memoryStore'
import { createDoorSession, LIST_EVERY_MS, RETRY_EVERY_MS } from '../lib/offlineDoor/session'
import type { SavedPage } from '../lib/offlineDoor/savedPage'
import type { DoorStore } from '../lib/offlineDoor/store'
import {
  at,
  codeOf,
  dayList,
  EVENING,
  NIGHT,
  PAGE_SAVED,
  savedPage,
  scan,
  screening,
  ticket,
} from '../lib/offlineDoor/testKit'
import { thisPhone } from '../lib/offlineDoor/thisPhone'
import { DoorStoreError, type OfflineScan, type OfflineScanResult } from '../lib/offlineDoor/types'
import { button, field, mountAdmin, setValue } from './admin/adminTestKit'
import { DoorPage } from './DoorPage'

/** The texts of the door without a connection, written out in each language's test. */
export interface OfflineDoorCopy {
  codeField: string
  check: string
  valid: string
  used: string
  usedDetail: string
  cancelled: string
  tooEarly: string
  forged: string
  proof: string
  counter: (inside: number) => string
  ready: string
  preparing: string
  notReady: string
  notSaved: string
  noReader: string
  offline: string
  offlineWithoutList: string
  offlineWithoutStore: string
  cannotSave: string
  looking: string
  returning: string
  unsent: string
  waiting: string
  waitingBySara: string
  waitingByBoth: string
  allSent: string
  listOf: string
  send: string
  sending: string
  notInList: string
  notInListWhy: string
  errorWithoutList: string
  errorNotSaved: string
  screeningGone: string
  tooMany: string
  conflictHeading: string
  conflictButton: string
  conflicts: [repeated: string, cancelled: string, rejected: string]
  close: string
  signOut: string
  signOutTitle: string
  signOutBody: string
  stay: string
}

export const person = (displayName: string, roles: Role[] = ['validator']): User => ({
  id: `${displayName.toLowerCase()}-id`,
  email: `${displayName.toLowerCase()}@seatline.dev`,
  displayName,
  roles,
})

export function signedIn(user: User, children: ReactNode, logout: () => Promise<void> = async () => {}) {
  const value = {
    status: 'authenticated' as const,
    user,
    login: async () => user,
    logout,
    retry: async () => {},
    hasRole: (...roles: Role[]) => roles.some((role) => user.roles.includes(role)),
  }
  return <AuthContext value={value}>{children}</AuthContext>
}

const valid: TicketVerdict = {
  result: 'Valid',
  reason: null,
  ticket: { id: 'seat-1', row: 'A', number: 1 },
  usedAt: null,
  usedBy: null,
  otherScreening: null,
}
const cut = () => new TypeError('Failed to fetch')
const resultOf = (sent: OfflineScan, more: Partial<OfflineScanResult> = {}): OfflineScanResult => ({
  id: sent.id,
  result: 'Admitted',
  ticket: { id: 'seat-1', row: 'A', number: 1 },
  movieTitle: 'Dune',
  scannedAt: sent.scannedAt,
  scannedBy: sent.scannedByName,
  usedAt: null,
  usedBy: null,
  ...more,
})

const realTimeout = setTimeout
/** Lets everything under way end: hashing a code takes real time, and the queries wait for a timer of no time. */
const settle = () =>
  act(async () => {
    for (let i = 0; i < 4; i++) {
      await new Promise<void>((resolve) => void realTimeout(resolve, 5))
      await vi.advanceTimersByTimeAsync(0)
    }
  })
const pass = async (ms: number) => {
  await act(() => vi.advanceTimersByTimeAsync(ms))
  await settle()
}

/** The door page in one language: the same story for both, so that no text is left without a test. */
export function describeOfflineDoor(copy: OfflineDoorCopy, camera: { read: (code: string, at: number) => void }) {
  let kit: ReturnType<typeof mountAdmin>
  let store: ReturnType<typeof memoryStore>
  let saved: SavedPage
  const api = {} as Record<'screenings' | 'validate' | 'tickets' | 'sendOfflineScans', ReturnType<typeof vi.fn>>

  const today = async () => {
    const list = await dayList()
    return {
      ...list,
      asOf: new Date(at('19:42')).toISOString(),
      screenings: [...list.screenings, screening('gone', '21:00', '22:00', { cancelled: true })],
      tickets: [
        ...list.tickets,
        await ticket(4, { requiresProof: true, typeName: 'Reduced' }),
        await ticket(5, { status: 'Cancelled' }),
      ],
    }
  }
  const up = () => {
    api.screenings.mockImplementation(async () => (await today()).screenings.filter((s) => !s.cancelled))
    api.validate.mockImplementation(async () => valid)
    api.tickets.mockImplementation(today)
    api.sendOfflineScans.mockImplementation(async (scans: OfflineScan[]) => scans.map((s) => resultOf(s)))
  }
  const down = () => {
    for (const request of Object.values(api)) request.mockImplementation(() => Promise.reject(cut()))
  }

  const text = () => (kit.container.textContent ?? '').replaceAll('\u00a0', ' ')
  const statuses = () => [...kit.container.querySelectorAll('[role=status]')].map((one) => one.textContent)
  const alerts = () => [...kit.container.querySelectorAll('[role=alert]')].map((one) => one.textContent).join('\n')
  const verdict = () => kit.container.querySelector('.fixed h2')?.textContent ?? null
  const counter = () => kit.container.querySelector('p[aria-label]')?.getAttribute('aria-label')
  const open = async (user = person('Sara'), kept: DoorStore = store) => {
    thisPhone.session = createDoorSession(kept)
    thisPhone.pageSaver = savedPage(saved)
    kit.unmount()
    kit = mountAdmin()
    kit.render(signedIn(user, <DoorPage />))
    await settle()
  }
  const check = async (code: string) => {
    setValue(field(kit.container, copy.codeField), code)
    act(() => button(kit.container, copy.check).click())
    await settle()
  }
  const dismiss = () => act(() => kit.container.querySelector<HTMLElement>('.fixed button')!.click())
  const letIn = async (n: number) => {
    await check(codeOf(n))
    expect(verdict()).toBe(copy.valid)
    dismiss()
  }

  beforeEach(() => {
    vi.useFakeTimers({
      toFake: ['Date', 'setTimeout', 'clearTimeout', 'setInterval', 'clearInterval'],
      now: at('19:42'),
    })
    vi.spyOn(console, 'error').mockImplementation(() => {})
    vi.spyOn(console, 'warn').mockImplementation(() => {})
    for (const name of ['screenings', 'validate', 'tickets', 'sendOfflineScans'] as const) {
      api[name] = vi.spyOn(doorApi, name) as unknown as ReturnType<typeof vi.fn>
    }
    store = memoryStore()
    saved = PAGE_SAVED
    kit = mountAdmin()
    up()
  })
  afterEach(() => {
    // The queries remember for the next test that the browser was offline.
    act(() => void window.dispatchEvent(new Event('online')))
    kit.unmount()
    vi.useRealTimers()
    vi.restoreAllMocks()
    localStorage.clear()
  })

  test('with a connection: ready, with the time of the list, which is not read out every minute', async () => {
    api.tickets.mockReturnValueOnce(new Promise(() => {}))
    await open()
    expect(statuses()).toContain(copy.preparing)
    await open()
    expect(text()).toContain(`${copy.ready} ${copy.listOf}`)
    expect(statuses()).toContain(copy.ready)
    const before = statuses()
    api.tickets.mockImplementation(async () => ({ ...(await today()), asOf: new Date(at('19:43')).toISOString() }))
    await pass(LIST_EVERY_MS)
    expect(text()).toContain(copy.listOf.replace('19:42', '19:43'))
    expect(statuses()).toEqual(before)
  })

  test('with a connection and no list: it says what is missing', async () => {
    api.tickets.mockRejectedValue(new ApiError(429, 'slow down'))
    await open()
    expect(statuses()).toContain(copy.notReady)
  })

  test('with the list but not the page or its reader: it says so, and nothing until it has tried', async () => {
    saved = { page: false, reader: false, tried: false }
    await open()
    expect(statuses()).toContain(copy.preparing)
    saved = { page: false, reader: false, tried: true }
    await open()
    expect(statuses()).toContain(copy.notSaved)
    saved = { page: true, reader: false, tried: true }
    await open()
    expect(statuses()).toContain(copy.noReader)
  })

  test('a 404 and a 429 are answers: today’s errors, and nothing goes offline', async () => {
    await open()
    api.validate.mockRejectedValueOnce(new ApiError(429, 'slow down'))
    await check(codeOf(1))
    expect(alerts()).toContain(copy.tooMany)
    api.validate.mockRejectedValueOnce(new ApiError(404, 'Screening not found.'))
    await check(codeOf(1))
    expect(alerts()).toContain(copy.screeningGone)
    expect(statuses()).toContain(copy.ready)
    expect(await store.waiting()).toEqual([])
  })

  test('the cut: the phone decides, says so and counts what waits, without reading out each one', async () => {
    await open()
    expect(counter()).toBe(copy.counter(0))
    down()
    await letIn(1)
    expect(statuses()).toContain(copy.offline)
    const said = statuses()
    expect(counter()).toBe(copy.counter(1))
    await letIn(2)
    expect(counter()).toBe(copy.counter(2))
    expect(text()).toContain(copy.waiting)
    await pass(RETRY_EVERY_MS)
    expect(statuses()).toEqual(said)
  })

  test('without a connection, the same verdicts as the server', async () => {
    await open()
    down()
    await letIn(1)
    await check(codeOf(1))
    expect(verdict()).toBe(copy.used)
    expect(alerts()).toContain(copy.usedDetail)
    dismiss()
    await check(codeOf(5))
    expect(alerts()).toContain(copy.cancelled)
    dismiss()
    await check('hello')
    expect(alerts()).toContain(copy.forged)
    dismiss()
    await check(codeOf(4))
    expect(verdict()).toBe(copy.valid)
    expect(alerts()).toContain(copy.proof)
    dismiss()
    setValue(kit.container.querySelector('select')!, NIGHT)
    await check(codeOf(3))
    expect(verdict()).toBe(copy.tooEarly)
  })

  test('a ticket that is not on the list: amber, admits nobody and stays until tapped', async () => {
    await open()
    down()
    await check(codeOf(99))
    expect(verdict()).toBe(copy.notInList)
    expect(alerts()).toContain(copy.notInListWhy)
    expect(kit.container.querySelector('.fixed')!.className).toContain('bg-verdict-warn')
    await pass(60_000)
    expect(verdict()).toBe(copy.notInList)
    dismiss()
    expect(verdict()).toBeNull()
    expect(await store.waiting()).toEqual([])
  })

  test('the browser knows that it is offline and the check still goes through', async () => {
    await open()
    down()
    act(() => void window.dispatchEvent(new Event('offline')))
    await settle()
    expect(statuses()).toContain(copy.offline)
    await letIn(1)
    act(() => void window.dispatchEvent(new Event('online')))
    await settle()
  })

  test('opened without a connection, it offers the screenings of the list it has, but not the cancelled ones', async () => {
    await open()
    down()
    await open()
    const options = [...kit.container.querySelectorAll('option')].map((option) => option.value)
    expect(options).toEqual([EVENING, NIGHT])
    expect(alerts()).toBe('')
  })

  test('without a connection, a phone with the wrong time goes by the time of the server', async () => {
    vi.setSystemTime(at('17:42'))
    const { opensAt } = (await today()).screenings.find(({ id }) => id === EVENING)!
    const hint = t.door.opensAtHint(formatTime(opensAt)).replaceAll('\u00a0', ' ')
    await open()
    expect(text()).toContain(hint)
    down()
    await pass(LIST_EVERY_MS)
    expect(statuses()).toContain(copy.offline)
    expect(text()).not.toContain(hint)
  })

  test('a list that took long does not take the counter back', async () => {
    let arrive!: () => void
    api.tickets.mockReturnValueOnce(new Promise((resolve) => (arrive = () => void today().then(resolve))))
    await open()
    await pass(5_000)
    api.screenings.mockImplementation(async () => (await today()).screenings.map((s) => ({ ...s, inside: 7 })))
    await letIn(1)
    await settle()
    expect(counter()).toBe(copy.counter(7))
    arrive()
    await settle()
    expect(statuses()).toContain(copy.ready)
    expect(counter()).toBe(copy.counter(7))
  })

  test('no list and no connection: today’s error and the reason', async () => {
    api.tickets.mockRejectedValue(new ApiError(429, 'slow down'))
    await open()
    down()
    await check(codeOf(1))
    expect(verdict()).toBeNull()
    expect(alerts()).toContain(copy.errorWithoutList)
    expect(statuses()).toContain(copy.offlineWithoutList)
  })

  test('an admission that cannot be stored is an error, never green', async () => {
    const broken: DoorStore = {
      ...store,
      admit: async () => {
        throw new DoorStoreError('no space')
      },
    }
    await open(person('Sara'), broken)
    down()
    await check(codeOf(1))
    expect(verdict()).toBeNull()
    expect(alerts()).toContain(copy.errorNotSaved)
    expect(counter()).toBe(copy.counter(0))
  })

  test('a phone that cannot save anything says so, with a connection and without one', async () => {
    const useless = new Proxy(store, {
      get: () => async () => {
        throw new DoorStoreError('no database', null, true)
      },
      ownKeys: (target) => Reflect.ownKeys(target),
    })
    await open(person('Sara'), useless)
    expect(statuses()).toContain(copy.cannotSave)
    await letIn(1)
    down()
    await check(codeOf(2))
    expect(verdict()).toBeNull()
    expect(statuses()).toContain(copy.offlineWithoutStore)
  })

  test('the connection returns: the phone goes on until all is sent, and a copy is still caught', async () => {
    await open()
    down()
    await letIn(1)
    await letIn(2)
    up()
    api.sendOfflineScans.mockResolvedValue([])
    await pass(RETRY_EVERY_MS)
    expect(statuses()).toContain(copy.returning)
    expect(text()).toContain(copy.waiting)
    await check(codeOf(1))
    expect(verdict()).toBe(copy.used)
    dismiss()
    up()
    act(() => button(kit.container, copy.send).click())
    await settle()
    expect(statuses()).toContain(copy.allSent)
    await pass(RETRY_EVERY_MS)
    expect(statuses()).toContain(copy.ready)
  })

  test('the counter adds what waits once, and not again when the server has it', async () => {
    await open()
    down()
    await letIn(1)
    expect(counter()).toBe(copy.counter(1))
    up()
    const counted = async () => {
      const list = await today()
      return {
        ...list,
        screenings: list.screenings.map((s) => (s.id === EVENING ? { ...s, inside: 1 } : s)),
        tickets: list.tickets.map((one, i) => (i === 0 ? { ...one, status: 'Used' as const } : one)),
      }
    }
    api.tickets.mockImplementation(counted)
    api.screenings.mockImplementation(async () => (await counted()).screenings)
    await pass(RETRY_EVERY_MS)
    expect(counter()).toBe(copy.counter(1))
    await pass(LIST_EVERY_MS)
    expect(counter()).toBe(copy.counter(1))
  })

  test('what could not be sent yet waits, and the page says that it will try again', async () => {
    await open()
    down()
    await letIn(1)
    await letIn(2)
    up()
    api.sendOfflineScans.mockRejectedValue(new ApiError(429, 'slow down'))
    await pass(RETRY_EVERY_MS)
    expect(statuses()).toContain(copy.unsent)
    expect(text()).toContain(copy.waiting)
    expect(alerts()).toBe('')
  })

  test('another person sees whose admissions wait, and they are sent with that name', async () => {
    down()
    for (const n of [1, 2]) {
      const { id } = (await store.scanIdFor(codeOf(n), EVENING)) as { id: string }
      await store.admit(scan(n, id))
    }
    await open(person('Marcos'))
    expect(text()).toContain(copy.waitingBySara)
    up()
    await open(person('Sara'))
    await store.saveList(await today(), 0, (await store.beginList()).turn)
    down()
    const { id } = (await store.scanIdFor(codeOf(4), EVENING)) as { id: string }
    await store.admit(scan(4, id, { scannedById: 'marcos-id', scannedByName: 'Marcos' }))
    const { id: own } = (await store.scanIdFor(codeOf(3), NIGHT)) as { id: string }
    await store.admit(scan(3, own, { screeningId: NIGHT }))
    await open(person('Marcos'))
    expect(text()).toContain(copy.waitingByBoth)
    up()
    await pass(RETRY_EVERY_MS)
    const sent = api.sendOfflineScans.mock.lastCall![0] as OfflineScan[]
    expect(sent.map((one) => one.scannedByName)).toEqual(['Marcos', 'Sara'])
    expect(statuses()).toContain(copy.allSent)
  })

  test('conflicts say what happened and stay until closed, also after a reload', async () => {
    await open()
    down()
    await letIn(1)
    await letIn(2)
    await letIn(4)
    up()
    const usedAt = new Date(at('19:40')).toISOString()
    api.sendOfflineScans.mockImplementation(async (scans: OfflineScan[]) => [
      resultOf(scans[0], { result: 'Repeated', usedAt, usedBy: 'Marcos' }),
      resultOf(scans[1], { result: 'Cancelled', ticket: { id: 'seat-2', row: 'A', number: 2 } }),
      resultOf(scans[2], { result: 'Rejected', ticket: null, movieTitle: null }),
    ])
    await pass(RETRY_EVERY_MS)
    const shown = () => [...kit.container.querySelectorAll('li')].map((one) => one.textContent)
    const all = copy.conflicts.map((conflict) => conflict + copy.close)
    expect(shown()).toEqual(all)
    expect(statuses()).toContain(copy.conflictHeading)
    await open()
    expect(shown()).toEqual(all)
    const buttons = () => [...kit.container.querySelectorAll<HTMLElement>('li button')]
    act(() => buttons()[0].click())
    await settle()
    expect(shown()).toEqual(all.slice(1))
    expect(document.activeElement).toBe(buttons()[0])
    await open()
    expect(shown()).toEqual(all.slice(1))
    act(() => buttons()[1].click())
    await settle()
    expect(document.activeElement).toBe(buttons()[0])
    act(() => buttons()[0].click())
    await settle()
    expect(shown()).toEqual([])
    expect(document.activeElement).not.toBe(document.body)
    expect(kit.container.querySelector('section[aria-label]')?.hasAttribute('hidden')).toBe(true)
  })

  const withConflicts = async (kept: DoorStore = store) => {
    await open(person('Sara'), kept)
    down()
    await letIn(1)
    await letIn(2)
    await letIn(4)
    up()
    api.sendOfflineScans.mockImplementation(async (scans: OfflineScan[]) =>
      scans.map((s) => resultOf(s, { result: 'Repeated' })),
    )
    await pass(RETRY_EVERY_MS)
  }
  const tick = () => kit.container.querySelector('path[d^="M4 12.5"]')

  test('conflicts are announced at the top, with a way to them and without a tick', async () => {
    const scroll = vi.fn()
    HTMLElement.prototype.scrollIntoView = scroll
    await open()
    expect(tick()).not.toBeNull()
    await withConflicts()
    expect(statuses()).toContain(copy.allSent)
    expect(statuses()).toContain(copy.conflictHeading)
    expect(tick()).toBeNull()
    const toList = button(kit.container, copy.conflictButton)
    expect(toList.compareDocumentPosition(kit.container.querySelector('select')!)).toBe(
      Node.DOCUMENT_POSITION_FOLLOWING,
    )
    expect(toList.className).toContain('min-h-11')
    act(() => toList.click())
    expect(document.activeElement?.tagName).toBe('H2')
    expect(scroll.mock.contexts.at(-1)).toBe(document.activeElement)
    await pass(RETRY_EVERY_MS)
    expect(statuses()).toContain(copy.ready)
    expect(tick()).toBeNull()
  })

  test('a conflict that cannot be closed says so next to it', async () => {
    const stuck: DoorStore = {
      ...store,
      closeConflict: async () => {
        throw new DoorStoreError('no space')
      },
    }
    await withConflicts(stuck)
    const items = () => [...kit.container.querySelectorAll('li')]
    act(() => items()[1].querySelector('button')!.click())
    await settle()
    expect(items().map((item) => item.querySelector('[role=alert]') !== null)).toEqual([false, true, false])
  })

  test('the camera filter works as online: a code held in view is checked once, and again after a failure', async () => {
    await open()
    down()
    const read = async (code: string) => {
      act(() => camera.read(code, Date.now()))
      await settle()
    }
    await read(codeOf(1))
    expect(verdict()).toBe(copy.valid)
    dismiss()
    await read(codeOf(1))
    expect(verdict()).toBeNull()
    await read(codeOf(2))
    expect(verdict()).toBe(copy.valid)
    dismiss()
    await act(() => vi.advanceTimersByTimeAsync(3_000))
    await read(codeOf(1))
    expect(verdict()).toBe(copy.used)
    dismiss()

    store = memoryStore()
    up()
    api.tickets.mockRejectedValue(new ApiError(429, 'slow down'))
    await open()
    down()
    await read(codeOf(1))
    expect(alerts()).toContain(copy.errorWithoutList)
    // The next try of the camera leaves the error in place, so that it is not read out again.
    const check = vi.spyOn(thisPhone.session, 'check')
    await read(codeOf(1))
    expect(check).not.toHaveBeenCalled()
    await pass(2_000)
    act(() => camera.read(codeOf(1), Date.now()))
    expect(alerts()).toContain(copy.errorWithoutList)
    await settle()
    expect(check).toHaveBeenCalledTimes(1)
    await read(codeOf(2))
    expect(check).toHaveBeenCalledTimes(2)
    up()
    await pass(RETRY_EVERY_MS)
    await read(codeOf(1))
    expect(verdict()).toBe(copy.valid)
  })

  test('a code held in view behind a verdict that stays is not sent again when it is tapped away', async () => {
    await open()
    down()
    const check = vi.spyOn(thisPhone.session, 'check')
    const read = async () => {
      act(() => camera.read(codeOf(99), Date.now()))
      await settle()
    }
    await read()
    for (let i = 0; i < 5; i++) {
      await pass(2_000)
      await read()
    }
    expect(verdict()).toBe(copy.notInList)
    act(() => void window.dispatchEvent(new KeyboardEvent('keydown', { key: 'Escape' })))
    await read()
    expect(verdict()).toBeNull()
    expect(check).toHaveBeenCalledTimes(1)
  })

  test('an error is brought into view', async () => {
    const scroll = vi.fn()
    HTMLElement.prototype.scrollIntoView = scroll
    await open()
    api.validate.mockRejectedValueOnce(new ApiError(429, 'slow down'))
    await check(codeOf(1))
    expect((scroll.mock.contexts.at(-1) as HTMLElement).getAttribute('role')).toBe('alert')
  })

  test('when the browser is online again the screenings are asked for', async () => {
    await open()
    act(() => void window.dispatchEvent(new Event('offline')))
    await settle()
    const refetched = vi.fn()
    kit.client.getQueryCache().subscribe(({ query, type }) => {
      if (type === 'updated' && query.state.fetchStatus === 'fetching') refetched()
    })
    await kit.client.invalidateQueries({ refetchType: 'none' })
    expect(refetched).not.toHaveBeenCalled()
    act(() => void window.dispatchEvent(new Event('online')))
    await settle()
    expect(refetched).toHaveBeenCalled()
  })

  test('on a network that hangs, the page has everything it needs at once', async () => {
    await open()
    for (const request of Object.values(api)) request.mockReturnValue(new Promise(() => {}))
    await open()
    expect(kit.container.querySelector('select')?.value).toBe(EVENING)
    expect(field(kit.container, copy.codeField)).toBeTruthy()
  })

  test('opened with something to send, it looks for a connection before talking of one', async () => {
    await open()
    down()
    await letIn(1)
    await letIn(2)
    for (const request of Object.values(api)) request.mockReturnValue(new Promise(() => {}))
    await open()
    expect(statuses()).toContain(copy.looking)
    expect(text()).toContain(copy.waiting)
    const buttons = [...kit.container.querySelectorAll('button')].map((one) => one.textContent)
    expect(buttons).not.toContain(copy.send)
    expect(buttons).not.toContain(copy.sending)
  })

  const signedInAt = async (user: User, logout: () => Promise<void>) => {
    kit.render(<MemoryRouter>{signedIn(user, <Layout />, logout)}</MemoryRouter>)
    await settle()
    act(() => button(kit.container, copy.signOut).click())
    await settle()
  }
  const withDialogs = () => {
    // jsdom has the element but not its methods.
    HTMLDialogElement.prototype.showModal = function () {
      this.open = true
    }
    HTMLDialogElement.prototype.close = function () {
      this.open = false
    }
  }

  test('signing out with nothing to send asks nothing and deletes the list', async () => {
    await open()
    expect(await store.readList()).not.toBeNull()
    const logout = vi.fn(async () => {})
    await signedInAt(person('Sara'), logout)
    expect(kit.container.querySelector('dialog')).toBeNull()
    expect(logout).toHaveBeenCalledTimes(1)
    expect(await store.readList()).toBeNull()
  })

  test('signing out with nothing to send does not wait for the phone', async () => {
    await open()
    const waiting = vi.spyOn(thisPhone.session, 'waiting').mockReturnValue(new Promise(() => {}))
    const logout = vi.fn(async () => {})
    kit.render(<MemoryRouter>{signedIn(person('Sara'), <Layout />, logout)}</MemoryRouter>)
    await settle()
    act(() => button(kit.container, copy.signOut).click())
    expect(logout).toHaveBeenCalledTimes(1)
    expect(waiting).not.toHaveBeenCalled()
    await settle()
    expect(await store.readList()).toBeNull()
  })

  test('if something seems to wait and the phone does not answer in 2 seconds, it is asked with that', async () => {
    withDialogs()
    await open()
    down()
    await letIn(1)
    await letIn(2)
    vi.spyOn(thisPhone.session, 'waiting').mockReturnValue(new Promise(() => {}))
    const logout = vi.fn(async () => {})
    await signedInAt(person('Sara'), logout)
    await pass(1_900)
    expect(kit.container.querySelector('dialog')).toBeNull()
    await pass(100)
    expect(kit.container.querySelector('dialog')?.textContent).toContain(copy.signOutBody)
    expect(logout).not.toHaveBeenCalled()
  })

  test('if what seemed to wait does not, nothing is asked', async () => {
    await open()
    hintWaiting(2)
    const logout = vi.fn(async () => {})
    await signedInAt(person('Sara'), logout)
    expect(kit.container.querySelector('dialog')).toBeNull()
    expect(logout).toHaveBeenCalledTimes(1)
  })

  test('signing out with admissions waiting says how many and what happens to them', async () => {
    withDialogs()
    await open()
    down()
    await letIn(1)
    await letIn(2)
    const logout = vi.fn(async () => {})
    await signedInAt(person('Sara'), logout)
    const dialog = () => kit.container.querySelector('dialog')
    expect(dialog()?.textContent).toContain(copy.signOutTitle)
    expect(dialog()?.textContent).toContain(copy.signOutBody)
    act(() => button(dialog()!, copy.stay).click())
    expect(dialog()).toBeNull()
    // The menu that had the button is closed, so the focus goes to the one that opens it.
    expect(document.activeElement?.hasAttribute('aria-expanded')).toBe(true)
    expect(logout).not.toHaveBeenCalled()
    expect(await store.readList()).not.toBeNull()

    act(() => button(kit.container, copy.signOut).click())
    await settle()
    act(() => button(dialog()!, copy.signOut).click())
    await settle()
    expect(logout).toHaveBeenCalledTimes(1)
    expect(dialog()).toBeNull()
    expect(await store.readList()).toBeNull()
    expect(await store.waiting()).toHaveLength(2)
  })

  test('if the phone cannot be read, what the page knows is waiting is enough to ask', async () => {
    withDialogs()
    await open()
    down()
    await letIn(1)
    await letIn(2)
    vi.spyOn(thisPhone.session, 'waiting').mockRejectedValue(new DoorStoreError('no'))
    const logout = vi.fn(async () => {})
    await signedInAt(person('Sara'), logout)
    expect(kit.container.querySelector('dialog')?.textContent).toContain(copy.signOutBody)
    expect(logout).not.toHaveBeenCalled()
  })

  test('for a customer signing out is as before, whatever waits on the phone', async () => {
    await open()
    down()
    await letIn(1)
    const waiting = vi.spyOn(thisPhone.session, 'waiting')
    const logout = vi.fn(async () => {})
    await signedInAt(person('Ana', ['customer']), logout)
    expect(logout).toHaveBeenCalledTimes(1)
    expect(waiting).not.toHaveBeenCalled()
    expect(await store.readList()).not.toBeNull()
  })
}
