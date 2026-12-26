import { afterEach, beforeEach, describe, expect, test, vi } from 'vitest'
import { inTurnOrTake } from './locks'

const never = () => new Promise<never>(() => {})
const wait = (ms: number) => new Promise((resolve) => setTimeout(resolve, ms))
let name = ''
let items: Map<string, string>

beforeEach(() => {
  // A lock that a test leaves taken stays taken.
  name = `test-${Math.random()}`
  items = new Map()
  vi.stubGlobal('localStorage', {
    getItem: (key: string) => items.get(key) ?? null,
    setItem: (key: string, value: string) => void items.set(key, value),
  })
})
afterEach(() => vi.unstubAllGlobals())

describe('inTurnOrTake', () => {
  test('one at a time, while the first one goes on, however long it takes in all', async () => {
    const order: string[] = []
    const first = inTurnOrTake(
      name,
      async (beat) => {
        for (let i = 0; i < 6; i++) {
          await wait(100)
          beat()
        }
        order.push('first')
        return 1
      },
      300,
    )
    const second = inTurnOrTake(name, async () => order.push('second'), 300)
    await Promise.all([first, second])
    expect(order).toEqual(['first', 'second'])
  })

  test('a tab suspended with the lock is not waited for beyond the patience, and those behind go one at a time', async () => {
    void inTurnOrTake(name, never, 200)
    let running = 0
    let most = 0
    const work = vi.fn(async () => {
      most = Math.max(most, ++running)
      await wait(50)
      running--
      return 'done'
    })
    const all = [1, 2, 3].map(() => inTurnOrTake(name, work, 200))
    await wait(120)
    expect(work).not.toHaveBeenCalled()
    expect(await Promise.all(all)).toEqual(['done', 'done', 'done'])
    expect([work.mock.calls.length, most]).toEqual([3, 1])
  })

  test('a page that opens long after the other was suspended does not start counting again', async () => {
    void inTurnOrTake(name, never, 60_000)
    await wait(20)
    items.set(`${name}.since`, String(Date.now() - 61_000))
    expect(await inTurnOrTake(name, async () => 'done', 60_000)).toBe('done')
  })

  test('the one that lost the lock ends its own work', async () => {
    let end!: (value: string) => void
    const first = inTurnOrTake(name, () => new Promise<string>((resolve) => (end = resolve)), 100)
    await inTurnOrTake(name, async () => 'second', 100)
    end('first')
    expect(await first).toBe('first')
  })

  test('without space to note anything each one counts from its own start', async () => {
    vi.stubGlobal('localStorage', {
      getItem: () => null,
      setItem: () => {
        throw new DOMException('Full.', 'QuotaExceededError')
      },
    })
    void inTurnOrTake(name, never, 150)
    expect(await inTurnOrTake(name, async () => 'done', 150)).toBe('done')
  })

  test('a failure of the work is the failure, once', async () => {
    const work = vi.fn(() => Promise.reject(new Error('mine')))
    await expect(inTurnOrTake(name, work, 100)).rejects.toThrow('mine')
    expect(work).toHaveBeenCalledTimes(1)
  })
})
