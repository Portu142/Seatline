// @vitest-environment jsdom
import { act } from 'react'
import { MemoryRouter } from 'react-router'
import { afterEach, beforeEach, describe, expect, test, vi } from 'vitest'
import { t } from '../../i18n'
import { ApiError } from '../../lib/api'
import { activityApi, activityRange, type ActivityEntry, type ActivityPage as Page } from '../../lib/activity'
import { button, click, field, mountAdmin, setValue } from './adminTestKit'
import { ActivityPage } from './ActivityPage'

const entry = (
  id: string,
  at: string,
  action: string,
  label: string,
  data: Record<string, unknown> = {},
): ActivityEntry => ({
  id,
  at,
  actorId: 'u1',
  actorName: 'Daniel Ruiz',
  action,
  subjectId: `s-${id}`,
  subjectLabel: label,
  data,
})

const actors = [
  { id: 'u1', name: 'Daniel Ruiz' },
  { id: 'u2', name: 'Marta Gil' },
  { id: null, name: '' },
]

const newest = entry('e3', '2026-12-19T12:00:00Z', 'order.cancelled', 'A1B2C3D4', { seats: 2, amount: 17, whole: true })
const middle = entry('e2', '2026-12-19T11:00:00Z', 'movie.updated', 'Dune', {
  changes: [
    { field: 'title', before: 'Dune', after: 'Dune: Part Two' },
    { field: 'synopsis', before: null, after: null },
  ],
})
const oldest = entry('e1', '2026-12-18T09:00:00Z', 'tariff.created', 'Student')

const page = (entries: ActivityEntry[], next: string | null = null): Page => ({ entries, next, actors })

let kit: ReturnType<typeof mountAdmin>
beforeEach(() => {
  kit = mountAdmin()
  vi.spyOn(console, 'error').mockImplementation(() => {})
})
afterEach(() => {
  kit.unmount()
  vi.restoreAllMocks()
})

async function open() {
  await act(async () => {
    kit.render(
      <MemoryRouter>
        <ActivityPage />
      </MemoryRouter>,
    )
  })
  await vi.waitFor(() => expect(kit.container.querySelector('[data-skeleton]')).toBeNull())
}

const rows = () => [...kit.container.querySelectorAll('li[data-entry]')]
const rowTexts = () => rows().map((row) => row.textContent ?? '')

describe('ActivityPage', () => {
  test('lists the entries newest first as sentences with their time', async () => {
    const list = vi.spyOn(activityApi, 'list').mockResolvedValue(page([newest, middle, oldest]))
    await open()
    const texts = rowTexts()
    expect(texts).toHaveLength(3)
    expect(texts[0]).toContain('Daniel Ruiz cancelled order A1B2C3D4: 2 seats, €17.00 refunded')
    expect(texts[1]).toContain('Daniel Ruiz edited the film Dune')
    expect(texts[2]).toContain('Daniel Ruiz created the tariff Student')
    // 12:00 UTC on 19 December is 13:00 in Madrid.
    expect(kit.container.querySelector('li[data-entry] time')!.textContent).toContain('13:00')
    expect(kit.container.querySelector('h2')!.textContent).toBe(t.activity.title)
    // The first request is the default range: the last 30 days.
    expect(list.mock.calls[0][0]).toMatchObject({ ...activityRange(30) })
    expect(list.mock.calls[0][0].actor).toBeUndefined()
  })

  test('selecting a person and a kind asks again with actor and category', async () => {
    const list = vi.spyOn(activityApi, 'list').mockResolvedValue(page([newest]))
    await open()
    setValue(field(kit.container, t.activity.person), 'u2')
    await vi.waitFor(() => expect(list.mock.calls.at(-1)![0]).toMatchObject({ actor: 'u2' }))
    setValue(field(kit.container, t.activity.kind), 'orders')
    await vi.waitFor(() => expect(list.mock.calls.at(-1)![0]).toMatchObject({ actor: 'u2', category: 'orders' }))
    setValue(field(kit.container, t.activity.person), 'system')
    await vi.waitFor(() => expect(list.mock.calls.at(-1)![0]).toMatchObject({ actor: 'system', category: 'orders' }))
  })

  test('the person list offers the actors of the range, with "System" for the null one', async () => {
    vi.spyOn(activityApi, 'list').mockResolvedValue(page([newest]))
    await open()
    const options = [...field(kit.container, t.activity.person).querySelectorAll('option')].map((o) => [
      o.value,
      o.textContent,
    ])
    expect(options).toEqual([
      ['', t.activity.everyone],
      ['u1', 'Daniel Ruiz'],
      ['u2', 'Marta Gil'],
      ['system', t.activity.system],
    ])
  })

  test('"Load more" appends the next page with the cursor', async () => {
    const list = vi
      .spyOn(activityApi, 'list')
      .mockResolvedValueOnce(page([newest, middle], 'cursor-1'))
      .mockResolvedValueOnce(page([oldest]))
    await open()
    expect(rows()).toHaveLength(2)
    await click(button(kit.container, t.activity.loadMore))
    await vi.waitFor(() => expect(rows()).toHaveLength(3))
    expect(list.mock.calls[1][0]).toMatchObject({ before: 'cursor-1' })
    expect(rowTexts()[2]).toContain('created the tariff Student')
    // The last page has no cursor: no more button.
    expect([...kit.container.querySelectorAll('button')].some((b) => b.textContent === t.activity.loadMore)).toBe(false)
  })

  test('an edit row expands to "before → after" and hides redacted values', async () => {
    vi.spyOn(activityApi, 'list').mockResolvedValue(page([middle, oldest]))
    await open()
    expect(kit.container.textContent).not.toContain('Dune: Part Two')
    const toggle = button(kit.container, t.activity.showChanges)
    expect(toggle.getAttribute('aria-expanded')).toBe('false')
    await click(toggle)
    expect(toggle.getAttribute('aria-expanded')).toBe('true')
    const text = rows()[0].textContent ?? ''
    expect(text).toContain('Title: Dune → Dune: Part Two')
    expect(text).toContain('Changed the synopsis')
    // A creation has nothing to expand.
    expect(rows()[1].querySelector('button')).toBeNull()
  })

  test('the order code links to the Orders tab searched by that code', async () => {
    vi.spyOn(activityApi, 'list').mockResolvedValue(page([newest, middle]))
    await open()
    const links = [...kit.container.querySelectorAll('a')]
    expect(links).toHaveLength(1)
    expect(links[0].getAttribute('href')).toBe('/admin/orders?code=A1B2C3D4')
    expect(links[0].textContent).toBe('A1B2C3D4')
  })

  test('shows skeleton rows while loading', async () => {
    vi.spyOn(activityApi, 'list').mockReturnValue(new Promise(() => {}))
    await act(async () => {
      kit.render(
        <MemoryRouter>
          <ActivityPage />
        </MemoryRouter>,
      )
    })
    expect(kit.container.querySelector('[data-skeleton]')).not.toBeNull()
    expect(kit.container.textContent).toContain(t.activity.loading)
  })

  test('a failed load says so and retries', async () => {
    const list = vi
      .spyOn(activityApi, 'list')
      .mockRejectedValueOnce(new ApiError(500, 'boom'))
      .mockResolvedValueOnce(page([newest]))
    await open()
    expect(kit.container.querySelector('[role="alert"]')!.textContent).toContain(t.activity.loadError)
    await click(button(kit.container, t.errors.retry))
    await vi.waitFor(() => expect(rows()).toHaveLength(1))
    expect(list).toHaveBeenCalledTimes(2)
  })

  test('an empty log says what it records and when it starts', async () => {
    vi.spyOn(activityApi, 'list').mockResolvedValue(page([]))
    await open()
    expect(kit.container.textContent).toContain(t.activity.empty)
    expect([...kit.container.querySelectorAll('button')].some((b) => b.textContent === t.activity.clearFilters)).toBe(
      false,
    )
  })

  test('filters with no results offer to clear them', async () => {
    vi.spyOn(activityApi, 'list').mockImplementation(async (params) =>
      params.category === 'coupons' ? page([]) : page([newest]),
    )
    await open()
    setValue(field(kit.container, t.activity.kind), 'coupons')
    await vi.waitFor(() => expect(kit.container.textContent).toContain(t.activity.noResults))
    await click(button(kit.container, t.activity.clearFilters))
    await vi.waitFor(() => expect(rows()).toHaveLength(1))
    expect(field(kit.container, t.activity.kind).value).toBe('')
  })

  test('an inverted date range is not sent', async () => {
    const list = vi.spyOn(activityApi, 'list').mockResolvedValue(page([newest]))
    await open()
    const calls = list.mock.calls.length
    setValue(field(kit.container, t.activity.to), '2020-01-01')
    expect(kit.container.textContent).toContain(t.activity.badRange)
    expect(list.mock.calls.length).toBe(calls)
  })
})
