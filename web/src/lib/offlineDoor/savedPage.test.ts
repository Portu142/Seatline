// @vitest-environment jsdom
import { afterEach, beforeEach, expect, test, vi } from 'vitest'
import { createPageSaver, LOOK_EVERY_MS, type SavedPage } from './savedPage'

type Saved = Pick<SavedPage, 'page' | 'reader'>
const NOTHING = { page: false, reader: false }
const WHOLE = { page: true, reader: true }

/** A promise answered from outside. */
function deferred<T>() {
  let resolve!: (value: T) => void
  const promise = new Promise<T>((done) => (resolve = done))
  return { promise, resolve }
}

let phone: { status: Saved; save: () => Saved | Promise<Saved> }
let asked: string[]
const register = vi.fn()
const update = vi.fn(async () => {})
const persist = vi.fn(async () => false)
const persisted = vi.fn(async () => false)
const lock = vi.fn(async (_name: string, _options: LockOptions, _hold: () => Promise<void>) => {})
let stops: (() => void)[]

const worker = {
  async postMessage({ type }: { type: 'status' | 'save' }, [port]: MessagePort[]) {
    asked.push(type)
    port.postMessage(type === 'status' ? phone.status : await phone.save())
  },
}
const open = (workers: () => ServiceWorkerContainer | undefined = () => ({ register }) as never) => {
  const saver = createPageSaver(workers)
  const said: SavedPage[] = []
  saver.subscribe(() => said.push(saver.state()))
  stops.push(saver.start())
  return { saver, said }
}
const realTimeout = setTimeout
/** Messages between ports take real time. */
const settle = async () => {
  for (let i = 0; i < 6; i++) await new Promise<void>((resolve) => void realTimeout(resolve, 1))
}

beforeEach(() => {
  vi.useFakeTimers({ toFake: ['setInterval', 'clearInterval', 'setTimeout', 'clearTimeout'] })
  asked = []
  stops = []
  phone = { status: NOTHING, save: () => (phone.status = WHOLE) }
  register.mockReset().mockResolvedValue({ active: worker, waiting: null, installing: null, update })
  update.mockReset().mockResolvedValue()
  persist.mockClear()
  persisted.mockReset().mockResolvedValue(false)
  lock.mockClear()
  vi.stubGlobal('navigator', { ...navigator, storage: { persist, persisted }, locks: { request: lock } })
  document.head.innerHTML = '<script type="module" src="/assets/index-1.js"></script>'
})
afterEach(() => {
  stops.forEach((stop) => stop())
  document.head.innerHTML = ''
  vi.useRealTimers()
  vi.unstubAllGlobals()
})

test('it registers the worker for the door only, and says that the page is saved once it is', async () => {
  const saving = deferred<Saved>()
  phone.save = () => saving.promise
  const { saver, said } = open()
  await settle()
  expect(register).toHaveBeenCalledWith('/door-sw.js', { scope: '/door', updateViaCache: 'none' })
  expect(asked).toEqual(['status', 'save'])
  expect(saver.state()).toEqual({ ...NOTHING, tried: false })
  saving.resolve(WHOLE)
  await settle()
  expect(said).toEqual([{ ...WHOLE, tried: true }])
})

test('with a version already on the phone it is ready at once, and the new one is asked for anyway', async () => {
  phone.status = WHOLE
  phone.save = () => new Promise(() => {})
  const { saver } = open()
  await settle()
  expect(saver.state()).toEqual({ ...WHOLE, tried: true })
  expect(asked).toEqual(['status', 'save'])
})

test('a worker being installed for the first time is asked too', async () => {
  register.mockResolvedValue({ active: null, waiting: null, installing: worker, update })
  const { saver } = open()
  await settle()
  expect(saver.state()).toEqual({ ...WHOLE, tried: true })
})

test('the worker of the server is brought before saving, and it is the one that saves', async () => {
  const before = { postMessage: vi.fn(worker.postMessage) }
  const registration = { active: before, waiting: null, installing: null as unknown, update }
  register.mockResolvedValue(registration)
  update.mockImplementation(async () => void (registration.installing = worker))
  const { saver } = open()
  await settle()
  expect(before.postMessage.mock.calls.map(([message]) => message.type)).toEqual(['status'])
  expect(asked).toEqual(['status', 'save'])
  expect(saver.state()).toEqual({ ...WHOLE, tried: true })
})

test('a worker that cannot be brought, or takes too long, does not stop the one there is', async () => {
  update.mockRejectedValue(new TypeError('Failed to update'))
  const failed = open()
  await settle()
  expect(failed.saver.state()).toEqual({ ...WHOLE, tried: true })
  phone.status = NOTHING
  update.mockReturnValue(new Promise(() => {}))
  const slow = open()
  await settle()
  expect(slow.saver.state().tried).toBe(false)
  vi.advanceTimersByTime(10_000)
  await settle()
  expect(slow.saver.state()).toEqual({ ...WHOLE, tried: true })
})

test('what is missing is said, and tried again every minute until it is there', async () => {
  phone.save = () => ({ page: true, reader: false })
  const { saver } = open()
  await settle()
  expect(saver.state()).toEqual({ page: true, reader: false, tried: true })
  phone.save = () => (phone.status = WHOLE)
  vi.advanceTimersByTime(LOOK_EVERY_MS)
  await settle()
  expect(saver.state()).toEqual({ ...WHOLE, tried: true })
  asked = []
  vi.advanceTimersByTime(LOOK_EVERY_MS)
  await settle()
  expect(asked).toEqual(['status'])
})

test('when the connection returns the version of the server is asked for, also in the middle of a look', async () => {
  phone.status = WHOLE
  const first = deferred<Saved>()
  phone.save = () => first.promise
  open()
  await settle()
  expect(asked).toEqual(['status', 'save'])
  window.dispatchEvent(new Event('online'))
  first.resolve(WHOLE)
  await settle()
  expect(asked).toEqual(['status', 'save', 'status', 'save'])
  window.dispatchEvent(new Event('online'))
  await settle()
  expect(asked).toHaveLength(6)
})

test('a page that the browser deleted is no longer ready', async () => {
  const { saver, said } = open()
  await settle()
  phone.status = NOTHING
  phone.save = () => NOTHING
  vi.advanceTimersByTime(LOOK_EVERY_MS)
  await settle()
  expect(said.map(({ page }) => page)).toEqual([true, false])
  expect(saver.state()).toEqual({ ...NOTHING, tried: true })
})

test('it stops being ready before the next saving ends, and a hidden page does not look', async () => {
  const { saver } = open()
  await settle()
  phone.status = NOTHING
  phone.save = () => new Promise(() => {})
  asked = []
  const hidden = vi.spyOn(document, 'hidden', 'get').mockReturnValue(true)
  vi.advanceTimersByTime(LOOK_EVERY_MS)
  await settle()
  expect(asked).toEqual([])
  hidden.mockRestore()
  document.dispatchEvent(new Event('visibilitychange'))
  await settle()
  expect(saver.state()).toEqual({ ...NOTHING, tried: true })
})

test('no worker, one that cannot be registered or one that does not answer: not saved', async () => {
  const none = open(() => undefined)
  await settle()
  expect(none.saver.state()).toEqual({ ...NOTHING, tried: true })
  register.mockRejectedValue(new TypeError('Failed to register'))
  const failed = open()
  await settle()
  expect(failed.saver.state()).toEqual({ ...NOTHING, tried: true })
  register.mockReturnValue(new Promise(() => {}))
  const hung = open()
  await settle()
  for (let i = 0; i < 2; i++) {
    vi.advanceTimersByTime(10_000)
    await settle()
  }
  expect(hung.saver.state()).toEqual({ ...NOTHING, tried: true })
  register.mockResolvedValue({ active: { postMessage: () => {} }, waiting: null, installing: null, update })
  const silent = open()
  await settle()
  vi.advanceTimersByTime(10_000)
  await settle()
  expect(silent.saver.state().tried).toBe(false)
  vi.advanceTimersByTime(180_000)
  await settle()
  expect(silent.saver.state()).toEqual({ ...NOTHING, tried: true })
})

test('a saving that does not answer does not take back what is saved', async () => {
  phone.status = WHOLE
  phone.save = () => new Promise(() => {})
  const { saver } = open()
  await settle()
  vi.advanceTimersByTime(180_000)
  await settle()
  expect(saver.state()).toEqual({ ...WHOLE, tried: true })
})

test('the browser is asked once to keep the data, and a refusal changes nothing', async () => {
  const { saver } = open()
  stops.push(saver.start())
  await settle()
  expect(persist).toHaveBeenCalledTimes(1)
  expect(saver.state()).toEqual({ ...WHOLE, tried: true })
  persisted.mockResolvedValue(true)
  open()
  await settle()
  expect(persist).toHaveBeenCalledTimes(1)
  persisted.mockRejectedValue(new TypeError('no'))
  expect(open().saver.state().tried).toBe(false)
  await settle()
})

test('the page holds the version it runs until it closes', async () => {
  open()
  await settle()
  expect(lock).toHaveBeenCalledTimes(1)
  const [name, options, hold] = lock.mock.calls[0]
  expect(name).toBe('seatline.door-page:/assets/index-1.js')
  expect(options).toEqual({ mode: 'shared' })
  const ended = vi.fn()
  void hold().then(ended)
  await settle()
  expect(ended).not.toHaveBeenCalled()
})
