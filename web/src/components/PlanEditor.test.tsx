// @vitest-environment jsdom
import { act, useEffect, useState } from 'react'
import { afterEach, beforeEach, describe, expect, test, vi } from 'vitest'
import { t } from '../i18n'
import { click, field, mountAdmin, setValue } from '../pages/admin/adminTestKit'
import { PlanEditor } from './PlanEditor'

let kit: ReturnType<typeof mountAdmin>
let plan: string[]
let changes: number
beforeEach(() => {
  kit = mountAdmin()
  changes = 0
})
afterEach(() => {
  kit.unmount()
  vi.useRealTimers()
  vi.restoreAllMocks()
})

function Harness({ start, readOnly }: { start: string[]; readOnly?: boolean }) {
  const [drawn, setDrawn] = useState(start)
  useEffect(() => {
    plan = drawn
  }, [drawn])
  return (
    <PlanEditor
      plan={drawn}
      readOnly={readOnly}
      onChange={(edit) =>
        setDrawn((current) => {
          const next = edit(current)
          if (next !== current) changes++
          return next
        })
      }
    />
  )
}
const draw = (start: string[], readOnly = false) => kit.render(<Harness start={start} readOnly={readOnly} />)

const cellAt = (line: number, column: number) =>
  kit.container.querySelector<SVGGElement>(`[data-line="${line}"][data-column="${column}"]`)!
const names = () => [...kit.container.querySelectorAll('[data-line]')].map((cell) => cell.getAttribute('aria-label'))
const named = (name: string) => {
  const match = [...kit.container.querySelectorAll('[aria-label]')].find((e) => e.getAttribute('aria-label') === name)
  if (!match) throw new Error(`Nothing named "${name}"`)
  return match
}
const press = (target: Element) => act(() => void target.dispatchEvent(new MouseEvent('click', { bubbles: true })))
const pointer = (target: EventTarget, type: string, init: PointerEventInit = {}) =>
  act(() => {
    const defaults = { bubbles: true, cancelable: true, isPrimary: true, pointerType: 'mouse', button: 0, buttons: 1 }
    target.dispatchEvent(new PointerEvent(type, { ...defaults, ...init }))
  })
const key = (name: string, init: KeyboardEventInit = {}) =>
  act(() => {
    document.activeElement!.dispatchEvent(
      new KeyboardEvent('keydown', { key: name, bubbles: true, cancelable: true, ...init }),
    )
  })
const focused = () => document.activeElement?.getAttribute('aria-label')
const choose = (tool: string) => click(field(kit.container, tool))

describe('clicking', () => {
  test('applies the tool and updates letters, numbers and capacity', async () => {
    draw(['SSS', 'SSS'])
    expect(kit.container.textContent).toContain('6 seats')
    await choose('Empty')
    press(cellAt(1, 0))
    expect(plan).toEqual(['SSS', '_SS'])
    expect(names()).toEqual([
      'Row A, seat 1, standard',
      'Row A, seat 2, standard',
      'Row A, seat 3, standard',
      'Line 2, column 1, empty',
      'Row B, seat 1, standard',
      'Row B, seat 2, standard',
    ])
    expect(cellAt(1, 1).textContent).toBe('1')
    expect(kit.container.textContent).toContain('5 seats')

    await choose('Accessible')
    press(cellAt(1, 2))
    expect(cellAt(1, 2).getAttribute('aria-label')).toBe('Row B, seat 2, accessible')
    await choose('Seat')
    press(cellAt(1, 0))
    expect(plan).toEqual(['SSS', 'SSA'])
  })

  test('a header makes its line or column an aisle, and says so', () => {
    draw(['SS', 'SS', 'SS'])
    expect(named('Row B: make it an aisle').getAttribute('role')).toBe('button')
    press(named('Row B: make it an aisle'))
    expect(plan).toEqual(['SS', '__', 'SS'])
    expect(cellAt(2, 0).getAttribute('aria-label')).toBe('Row B, seat 1, standard')
    press(named('Line 2: fill it with seats'))
    press(named('Column 1: make it an aisle'))
    expect(plan).toEqual(['_S', '_S', '_S'])
    press(named('Column 1: fill it with seats'))
    expect(plan).toEqual(['SS', 'SS', 'SS'])
  })
})

describe('dragging', () => {
  test('with a mouse paints every cell crossed, once', async () => {
    draw(['SSSS', 'SSSS'])
    await choose('Empty')
    pointer(cellAt(0, 0), 'pointerdown')
    pointer(cellAt(0, 0), 'pointermove')
    pointer(cellAt(0, 1), 'pointermove')
    pointer(cellAt(0, 1), 'pointermove')
    pointer(cellAt(1, 1), 'pointermove')
    pointer(cellAt(1, 1), 'pointerup')
    expect(plan).toEqual(['__SS', 'S_SS'])
    expect(changes).toBe(3)
  })

  test('a fast one leaves no cell out', async () => {
    draw(['SSSSS', 'SSSSS', 'SSSSS'])
    await choose('Accessible')
    pointer(cellAt(0, 0), 'pointerdown')
    pointer(cellAt(0, 4), 'pointermove')
    pointer(cellAt(2, 4), 'pointermove')
    expect(plan).toEqual(['AAAAA', 'SSSSA', 'SSSSA'])
  })

  test('leaving the plan and coming back does not join the two places', async () => {
    draw(['SSSSS'])
    await choose('Empty')
    pointer(cellAt(0, 0), 'pointerdown')
    pointer(document.body, 'pointermove')
    pointer(cellAt(0, 4), 'pointermove')
    expect(plan).toEqual(['_SSS_'])
  })

  test('ends when the button is released outside the plan, or was released unseen', async () => {
    draw(['SSSS'])
    await choose('Empty')
    pointer(cellAt(0, 0), 'pointerdown')
    pointer(document.body, 'pointerup', { buttons: 0 })
    pointer(cellAt(0, 1), 'pointermove')
    expect(plan).toEqual(['_SSS'])
    pointer(cellAt(0, 1), 'pointerdown')
    pointer(cellAt(0, 2), 'pointermove', { buttons: 0 })
    pointer(cellAt(0, 3), 'pointermove')
    expect(plan).toEqual(['__SS'])
  })

  test('starts only with the main button, and never with a finger', async () => {
    draw(['SSSS'])
    await choose('Empty')
    pointer(cellAt(0, 0), 'pointerdown', { button: 2, buttons: 2 })
    pointer(cellAt(0, 1), 'pointermove', { buttons: 2 })
    pointer(cellAt(0, 1), 'pointerup')
    pointer(cellAt(0, 0), 'pointerdown', { pointerType: 'touch' })
    pointer(cellAt(0, 1), 'pointermove', { pointerType: 'touch' })
    expect(plan).toEqual(['SSSS'])
    press(cellAt(0, 1))
    expect(plan).toEqual(['S_SS'])
  })

  test('ends when the main button is released with another one held', async () => {
    draw(['SSSS'])
    await choose('Empty')
    pointer(cellAt(0, 0), 'pointerdown')
    pointer(cellAt(0, 1), 'pointermove', { buttons: 2 })
    pointer(cellAt(0, 2), 'pointermove', { buttons: 3 })
    expect(plan).toEqual(['_SSS'])
  })

  test('follows only the pointer that started it', async () => {
    draw(['SSSSS'])
    await choose('Empty')
    pointer(cellAt(0, 0), 'pointerdown', { pointerId: 1 })
    pointer(cellAt(0, 4), 'pointerdown', { pointerId: 2, pointerType: 'pen' })
    pointer(cellAt(0, 3), 'pointermove', { pointerId: 2, pointerType: 'pen' })
    pointer(cellAt(0, 3), 'pointerup', { pointerId: 2, pointerType: 'pen' })
    pointer(cellAt(0, 1), 'pointermove', { pointerId: 1 })
    expect(plan).toEqual(['__SSS'])
  })

  test('selects no text', () => {
    draw(['S'])
    expect(cellAt(0, 0).closest('.select-none')).not.toBeNull()
  })
})

describe('the keyboard', () => {
  test('has one stop and moves over empty cells and to the headers', () => {
    draw(['S_S', '___', 'SSS'])
    const stops = () => [...kit.container.querySelectorAll('svg [tabindex="0"]')]
    expect(stops()).toEqual([cellAt(0, 0)])
    act(() => cellAt(0, 0).focus())
    key('ArrowRight')
    expect(focused()).toBe('Line 1, column 2, empty')
    key('ArrowDown')
    expect(focused()).toBe('Line 2, column 2, empty')
    expect(stops()).toEqual([cellAt(1, 1)])
    key('End')
    expect(focused()).toBe('Line 2, column 3, empty')
    key('ArrowRight')
    expect(focused()).toBe('Line 2, column 3, empty')
    key('Home')
    key('ArrowLeft')
    expect(focused()).toBe('Line 2: fill it with seats')
    key('ArrowUp')
    expect(focused()).toBe('Row A: make it an aisle')
    key('ArrowUp')
    expect(focused()).toBe('Row A: make it an aisle')
    key('ArrowRight')
    key('ArrowUp')
    expect(focused()).toBe('Column 1: make it an aisle')
    expect(stops()).toHaveLength(1)
  })

  test('Space and Enter paint, and a key of the browser is left alone', async () => {
    draw(['SSS'])
    await choose('Empty')
    act(() => cellAt(0, 0).focus())
    key(' ')
    key('ArrowRight')
    key('Enter')
    expect(plan).toEqual(['__S'])
    key('ArrowLeft', { altKey: true })
    expect(focused()).toBe('Line 1, column 2, empty')
    key('ArrowUp')
    key('Enter')
    key('Enter', { repeat: true })
    expect(plan).toEqual(['_SS'])
  })

  test('the stop stays in the plan when it shrinks', () => {
    draw(['SSS'])
    act(() => cellAt(0, 2).focus())
    setValue(field(kit.container, 'Columns'), '2')
    expect(kit.container.querySelectorAll('svg [tabindex="0"]')).toHaveLength(1)
  })
})

describe('the size', () => {
  const type = (label: string, value: string) => setValue(field(kit.container, label), value)

  test('changes with the fields and never passes 20 rows of 30 columns', () => {
    draw(['S_S'])
    type('Rows', '2')
    expect(plan).toEqual(['S_S', 'S_S'])
    type('Columns', '45')
    expect(plan[0]).toHaveLength(30)
    type('Rows', '')
    type('Rows', '0')
    expect(plan).toHaveLength(2)
  })

  test('typing "12" over an 8 loses nothing on the way through "1"', () => {
    draw(['SSA', 'SAS', 'ASS'])
    type('Rows', '1')
    expect(plan).toEqual(['SSA'])
    type('Rows', '12')
    expect(plan.slice(0, 4)).toEqual(['SSA', 'SAS', 'ASS', 'SSS'])
  })

  test('once something is painted, the size starts from there', () => {
    draw(['SS', 'AA'])
    type('Rows', '1')
    press(cellAt(0, 0))
    press(named('Column 1: make it an aisle'))
    type('Rows', '2')
    expect(plan).toEqual(['_S', '_S'])
  })

  test('the field shows the real size again when it loses the focus', () => {
    draw(['S'])
    const rows = field(kit.container, 'Rows')
    act(() => rows.focus())
    type('Rows', '99')
    expect(rows.value).toBe('99')
    act(() => rows.blur())
    expect(rows.value).toBe('20')
  })
})

describe('what is read out', () => {
  const status = () => kit.container.querySelector('[role="status"]')!.textContent

  test('is the capacity, once, some time after the last change and not during a drag', () => {
    vi.useFakeTimers()
    draw(['SSSS'])
    expect(status()).toBe('')
    act(() => (field(kit.container, 'Empty') as HTMLInputElement).click())
    pointer(cellAt(0, 0), 'pointerdown')
    pointer(cellAt(0, 1), 'pointermove')
    act(() => void vi.advanceTimersByTime(5000))
    expect(status()).toBe('')
    pointer(document.body, 'pointerup')
    expect(status()).toBe('')
    act(() => void vi.advanceTimersByTime(5000))
    expect(status()).toBe('2 seats')
  })

  test('includes why the plan cannot be saved', () => {
    vi.useFakeTimers()
    draw(['S'])
    press(named('Row A: make it an aisle'))
    act(() => void vi.advanceTimersByTime(5000))
    expect(status()).toBe('0 seats. The plan needs at least one seat.')
  })
})

test('painting one cell draws again only its line', async () => {
  draw(Array(20).fill('S'.repeat(30)))
  await choose('Accessible')
  const label = vi.spyOn(t.halls.editor, 'seatLabel')
  press(cellAt(10, 0))
  expect(label.mock.calls.length).toBeGreaterThan(0)
  expect(label.mock.calls.every(([row]) => row === 'K')).toBe(true)
  expect(label.mock.calls.length).toBeLessThanOrEqual(30)
})

test('an empty cell and a header can be seen, and neither looks like a seat', () => {
  draw(['S_'])
  const outline = (target: Element) => target.querySelector('rect[stroke]:not([stroke="var(--ink)"])')!
  const empty = outline(cellAt(0, 1))
  expect(empty.getAttribute('stroke')).toBe('var(--ink-soft)')
  expect(empty.getAttribute('stroke-dasharray')).not.toBeNull()
  expect(outline(named('Column 1: make it an aisle')).getAttribute('stroke')).toBe('var(--ink-soft)')
  expect(cellAt(0, 0).querySelector('[stroke-dasharray]')).toBeNull()
})

test('an empty cell stays in the background of a read-only plan', () => {
  draw(['S_'], true)
  const empty = cellAt(0, 1).querySelector('rect[stroke="var(--rule)"]')!
  expect(empty.getAttribute('stroke-dasharray')).toBeNull()
})

test('read-only: no tools, no headers to press and no painting, but the cells can be explored', () => {
  draw(['SA_'], true)
  expect(kit.container.querySelectorAll('input')).toHaveLength(0)
  expect(kit.container.querySelectorAll('[data-line]')).toHaveLength(3)
  press(cellAt(0, 0))
  pointer(cellAt(0, 0), 'pointerdown')
  pointer(cellAt(0, 1), 'pointermove')
  act(() => cellAt(0, 0).focus())
  key('Enter')
  key('ArrowLeft')
  expect(focused()).toBe('Row A, seat 1, standard')
  expect(cellAt(0, 0).getAttribute('aria-disabled')).toBe('true')
  expect(plan).toEqual(['SA_'])
  expect(changes).toBe(0)
})
