// @vitest-environment jsdom
import { act } from 'react'
import { afterEach, beforeEach, expect, test, vi } from 'vitest'
import { mountAdmin } from '../pages/admin/adminTestKit'
import { useSeatUpdates } from './useSeatUpdates'

const hub = vi.hoisted(() => ({
  built: 0,
  handlers: {} as Record<string, (message: unknown) => void>,
  connection: {
    state: 'Connected',
    on: (name: string, handler: (message: unknown) => void) => void (hub.handlers[name] = handler),
    onreconnected: () => {},
    start: vi.fn(async () => {}),
    stop: vi.fn(async () => {}),
    invoke: vi.fn(async () => {}),
  },
}))
vi.mock('@microsoft/signalr', () => {
  class HubConnectionBuilder {
    withUrl = () => this
    withAutomaticReconnect = () => this
    configureLogging = () => this
    build = () => {
      hub.built++
      return hub.connection
    }
  }
  return { HubConnectionBuilder, LogLevel: { Warning: 3 } }
})

const onChange = vi.fn()
const onReconnect = vi.fn()
function Page() {
  useSeatUpdates('s1', onChange, onReconnect)
  return null
}

let kit: ReturnType<typeof mountAdmin>
beforeEach(() => {
  hub.built = 0
  vi.clearAllMocks()
  kit = mountAdmin()
})
afterEach(() => {
  kit.unmount()
  vi.restoreAllMocks()
})
const watching = () => vi.waitFor(() => expect(hub.connection.invoke).toHaveBeenCalledWith('Watch', 's1'))

test('the page hears the changes of its screening, and lets it go when it closes', async () => {
  kit.render(<Page />)
  await watching()
  act(() => hub.handlers.SeatsChanged({ screeningId: 'other', seats: [] }))
  expect(onChange).not.toHaveBeenCalled()
  act(() => hub.handlers.SeatsChanged({ screeningId: 's1', seats: [{ id: 'a', state: 'Sold' }] }))
  expect(onChange).toHaveBeenCalledWith([{ id: 'a', state: 'Sold' }])
  expect(onReconnect).not.toHaveBeenCalled()

  kit.render(<p />)
  expect(hub.connection.invoke).toHaveBeenLastCalledWith('Unwatch', 's1')
  expect(hub.connection.stop).toHaveBeenCalledTimes(1)
})

test('a page that closes before the code arrives never connects', async () => {
  kit.render(<Page />)
  kit.render(<p />)
  await import('@microsoft/signalr')
  await new Promise((done) => setTimeout(done, 20))
  expect(hub.built).toBe(0)
})

test('if the code takes long, the page asks again for what it may have missed', async () => {
  const now = Date.now()
  const clock = vi.spyOn(Date, 'now').mockReturnValue(now)
  kit.render(<Page />)
  clock.mockReturnValue(now + 3_000)
  await watching()
  await vi.waitFor(() => expect(onReconnect).toHaveBeenCalledTimes(1))
})
