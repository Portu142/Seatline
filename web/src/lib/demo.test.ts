// @vitest-environment jsdom
import { QueryClient, QueryClientProvider } from '@tanstack/react-query'
import { act, createElement } from 'react'
import { createRoot, type Root } from 'react-dom/client'
import { afterEach, beforeEach, describe, expect, test, vi } from 'vitest'
import { tokens } from './api'
import { demoApi, useDemo, type DemoStatus } from './demo'

globalThis.IS_REACT_ACT_ENVIRONMENT = true

const off: DemoStatus = { publicDemo: false, resetEveryHours: null, nextResetAt: null }
const on = (nextResetAt: string | null): DemoStatus => ({ publicDemo: true, resetEveryHours: 24, nextResetAt })

let root: Root
let client: QueryClient
let seen: DemoStatus

function Probe({ onRead }: { onRead: (status: DemoStatus) => void }) {
  onRead(useDemo())
  return null
}

function render() {
  act(() =>
    root.render(
      createElement(QueryClientProvider, { client }, createElement(Probe, { onRead: (status) => (seen = status) })),
    ),
  )
}

const advance = (ms: number) => act(() => vi.advanceTimersByTimeAsync(ms))

beforeEach(() => {
  root = createRoot(document.createElement('div'))
  client = new QueryClient({ defaultOptions: { queries: { staleTime: Infinity, retry: false } } })
})
afterEach(() => {
  act(() => root.unmount())
  client.clear()
  tokens.clear()
  vi.useRealTimers()
  vi.restoreAllMocks()
  vi.unstubAllGlobals()
})

describe('demoApi.status', () => {
  const answer = (status: number, body: unknown) => {
    const fetch = vi.fn().mockResolvedValue(new Response(JSON.stringify(body), { status }))
    vi.stubGlobal('fetch', fetch)
    return fetch
  }

  test('asks /api/demo without a token', async () => {
    tokens.store({
      accessToken: 'secret',
      accessTokenExpiresAt: new Date(Date.now() + 600_000).toISOString(),
      refreshToken: 'refresh',
      refreshTokenExpiresAt: new Date(Date.now() + 600_000).toISOString(),
      user: { id: 'u1', email: 'a@b.c', displayName: 'A', roles: [] },
    })
    const fetch = answer(200, on(null))

    await expect(demoApi.status()).resolves.toEqual(on(null))

    expect(fetch).toHaveBeenCalledTimes(1)
    const [url, init] = fetch.mock.calls[0] as [string, RequestInit | undefined]
    expect(url).toMatch(/\/api\/demo$/)
    expect(new Headers(init?.headers).has('Authorization')).toBe(false)
  })

  test.each([401, 404, 500])('a %i fails and keeps the session', async (status) => {
    localStorage.setItem('seatline.refreshToken', 'refresh')
    const fetch = answer(status, {})

    await expect(demoApi.status()).rejects.toThrow()

    expect(fetch).toHaveBeenCalledTimes(1)
    expect(tokens.refreshToken).toBe('refresh')
  })
})

describe('useDemo', () => {
  test('is off while loading and when the request fails', async () => {
    vi.useFakeTimers()
    vi.spyOn(demoApi, 'status').mockRejectedValue(new TypeError('Failed to fetch'))
    render()
    expect(seen).toEqual(off)
    await advance(0)
    expect(seen).toEqual(off)
  })

  test('is off when the answer is not a public demo', async () => {
    vi.useFakeTimers()
    vi.spyOn(demoApi, 'status').mockResolvedValue({} as DemoStatus)
    render()
    await advance(0)
    expect(seen).toEqual(off)
  })

  test('reads again once when the next reset passes', async () => {
    vi.useFakeTimers()
    const first = new Date(Date.now() + 60_000).toISOString()
    const second = new Date(Date.now() + 86_460_000).toISOString()
    const status = vi.spyOn(demoApi, 'status').mockResolvedValueOnce(on(first)).mockResolvedValue(on(second))
    render()
    await advance(0)
    expect(seen).toEqual(on(first))

    // The server looks once a minute whether a reset is due: asking any sooner would get the old time back.
    await advance(60_000 + 89_000)
    expect(status).toHaveBeenCalledTimes(1)
    await advance(2_000)
    expect(status).toHaveBeenCalledTimes(2)
    expect(seen).toEqual(on(second))
  })

  test('also reads again when the page loaded while the reset was about to happen', async () => {
    vi.useFakeTimers()
    const first = new Date(Date.now() - 20_000).toISOString()
    const second = new Date(Date.now() + 86_400_000).toISOString()
    const status = vi.spyOn(demoApi, 'status').mockResolvedValueOnce(on(first)).mockResolvedValue(on(second))
    render()
    await advance(0)
    expect(seen).toEqual(on(null))

    await advance(71_000)

    expect(status).toHaveBeenCalledTimes(2)
    expect(seen).toEqual(on(second))
  })

  test('leaves out a time the server still reports after it passed, without asking again and again', async () => {
    vi.useFakeTimers()
    const first = new Date(Date.now() + 60_000).toISOString()
    const status = vi.spyOn(demoApi, 'status').mockResolvedValue(on(first))
    render()
    await advance(0)

    await advance(600_000)

    expect(status).toHaveBeenCalledTimes(2)
    expect(seen).toEqual(on(null))
  })

  test('leaves out the passed time when reading again fails', async () => {
    vi.useFakeTimers()
    const first = new Date(Date.now() + 60_000).toISOString()
    vi.spyOn(demoApi, 'status').mockResolvedValueOnce(on(first)).mockRejectedValue(new TypeError('Failed to fetch'))
    render()
    await advance(0)

    await advance(600_000)

    expect(seen).toEqual(on(null))
  })
})
