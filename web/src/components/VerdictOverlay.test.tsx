// @vitest-environment jsdom
import { act } from 'react'
import { createRoot, type Root } from 'react-dom/client'
import { afterEach, beforeEach, describe, expect, test, vi } from 'vitest'
import { t } from '../i18n'
import type { TicketVerdict } from '../lib/door'
import type { LocalVerdict } from '../lib/offlineDoor/types'
import { VERDICT_MS, VerdictOverlay } from './VerdictOverlay'

declare global {
  var IS_REACT_ACT_ENVIRONMENT: boolean
}
globalThis.IS_REACT_ACT_ENVIRONMENT = true

let container: HTMLDivElement
let root: Root

beforeEach(() => {
  container = document.createElement('div')
  document.body.append(container)
  root = createRoot(container)
})

afterEach(() => {
  act(() => root.unmount())
  container.remove()
})

const valid = (ticketType: TicketVerdict['ticketType']): TicketVerdict => ({
  result: 'Valid',
  reason: null,
  ticket: { id: 't', row: 'F', number: 12 },
  usedAt: null,
  usedBy: null,
  otherScreening: null,
  ticketType,
})

describe('VerdictOverlay', () => {
  test('a Valid verdict whose type requires proof asks for it, with the type name from the API', () => {
    act(() =>
      root.render(<VerdictOverlay verdict={valid({ name: 'Reduced', requiresProof: true })} onDone={() => {}} />),
    )
    expect(container.textContent).toContain(t.door.askProof('Reduced'))
    expect(t.door.askProof('Reduced')).toMatch(/^Reduced: ask for proof$/)
  })

  test('nothing extra for a type that does not require proof, or an older API', () => {
    act(() =>
      root.render(<VerdictOverlay verdict={valid({ name: 'General', requiresProof: false })} onDone={() => {}} />),
    )
    expect(container.textContent).not.toContain('proof')
    expect(container.textContent).not.toContain('General')
    act(() => root.render(<VerdictOverlay verdict={valid(null)} onDone={() => {}} />))
    expect(container.textContent).not.toContain('proof')
  })

  test.each([
    ['closes by itself', valid(null), 1],
    [
      'stays when it has to be read',
      { ...valid(null), result: 'NotValid', reason: 'not_in_list', listAt: '2026-12-24T18:42:00Z' },
      0,
    ],
  ] as [string, LocalVerdict, number][])('a verdict %s', (_, verdict, closed) => {
    vi.useFakeTimers()
    const onDone = vi.fn()
    act(() => root.render(<VerdictOverlay verdict={verdict} onDone={onDone} />))
    expect(container.querySelectorAll('.verdict-timer')).toHaveLength(closed)
    act(() => void vi.advanceTimersByTime(VERDICT_MS * 10))
    expect(onDone).toHaveBeenCalledTimes(closed)
    vi.useRealTimers()
  })

  test('the one that waits for a tap says so in full contrast, and Escape closes it', () => {
    const onDone = vi.fn()
    const verdict: LocalVerdict = {
      ...valid(null),
      result: 'NotValid',
      reason: 'not_in_list',
      listAt: '2026-12-24T18:42:00Z',
    }
    act(() => root.render(<VerdictOverlay verdict={verdict} onDone={onDone} />))
    const tap = [...container.querySelectorAll('p')].find((p) => p.textContent === t.door.dismiss)!
    expect(tap.className).toContain('text-xl')
    expect(tap.className).not.toContain('opacity')
    act(() => void window.dispatchEvent(new KeyboardEvent('keydown', { key: 'Escape' })))
    expect(onDone).toHaveBeenCalledTimes(1)
  })
})
