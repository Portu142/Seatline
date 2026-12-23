// @vitest-environment jsdom
import { act } from 'react'
import { MemoryRouter } from 'react-router'
import { afterEach, beforeEach, describe, expect, test, vi } from 'vitest'
import { t } from '../../i18n'
import { ApiError } from '../../lib/api'
import { queryKeys } from '../../lib/catalog'
import { hallsApi, type AdminHall } from '../../lib/halls'
import { button, click, mountAdmin } from './adminTestKit'
import { HallsPage } from './HallsPage'

const HALL_2 = [
  '____SSSSSSSS____',
  'SSS_SSSSSSSS_SSS',
  'SSS_SSSSSSSS_SSS',
  'SSS_SSSSSSSS_SSS',
  '________________',
  'SSS_SSSSSSSS_SSS',
  'SSS_SSSSSSSS_SSS',
  'SSS_SSSSSSSS_SSS',
  'AA__SSSSSSSS__AA',
]
const used: AdminHall = {
  id: 'h2',
  name: 'Hall 2',
  plan: HALL_2,
  capacity: 104,
  active: true,
  upcomingScreenings: 14,
  planLocked: true,
}
const fresh: AdminHall = {
  id: 'h3',
  name: 'Dorada',
  plan: ['SAS'],
  capacity: 3,
  active: true,
  upcomingScreenings: 0,
  planLocked: false,
}
const closed: AdminHall = { ...used, id: 'h4', name: 'Hall 4', active: false, upcomingScreenings: 1 }

let kit: ReturnType<typeof mountAdmin>
beforeEach(() => {
  kit = mountAdmin()
  vi.spyOn(console, 'error').mockImplementation(() => {})
})
afterEach(() => {
  kit.unmount()
  vi.restoreAllMocks()
})

/** The query client reports a result one timer after it arrives, so one tick is not enough. */
async function settle() {
  for (let i = 0; i < 2; i++) await act(() => new Promise<void>((resolve) => setTimeout(resolve, 0)))
}

async function renderPage(...halls: AdminHall[]) {
  const list = vi.spyOn(hallsApi, 'list').mockResolvedValue(halls)
  kit.render(
    <MemoryRouter>
      <HallsPage />
    </MemoryRouter>,
  )
  await settle()
  return list
}

const items = () => [...kit.container.querySelectorAll<HTMLElement>('ul > li')]
const hasButton = (name: string) =>
  [...kit.container.querySelectorAll('button')].some((b) => b.getAttribute('aria-label') === name)
const link = (name: string) =>
  [...kit.container.querySelectorAll('a')].find((a) => (a.getAttribute('aria-label') ?? a.textContent) === name)
const alertText = () => kit.container.querySelector('[role="alert"]')?.textContent

describe('the list', () => {
  test('each hall shows its drawing, name, seats, state and upcoming screenings', async () => {
    await renderPage(used, fresh, closed)
    const [first, second, third] = items()

    expect(first.textContent).toContain('Hall 2')
    expect(first.textContent).toContain('104 seats')
    expect(first.textContent).toContain('Active')
    expect(first.textContent).toContain('14 upcoming screenings')
    const drawing = first.querySelector('svg[role="img"]')!
    expect(drawing.getAttribute('aria-label')).toBe('Plan of Hall 2')
    const outlines = [...drawing.querySelectorAll('[data-seats]')].map((path) => path.getAttribute('d') ?? '')
    expect(outlines.join('').match(/M/g)).toHaveLength(104)

    expect(second.textContent).toContain('Dorada')
    expect(second.textContent).toContain('No upcoming screenings')
    expect(third.textContent).toContain('Inactive')
    expect(third.textContent).toContain('1 upcoming screening')
    expect(third.textContent).not.toContain('1 upcoming screenings')
  })

  test('the drawing tells accessible seats apart', async () => {
    await renderPage(fresh)
    const seats = (kind: string) =>
      kit.container.querySelector(`[data-seats="${kind}"]`)?.getAttribute('d')?.match(/M/g)?.length
    expect(seats('Standard')).toBe(2)
    expect(seats('Accessible')).toBe(1)
  })

  test('New, Edit and Duplicate are links, named after their hall', async () => {
    await renderPage(used, fresh)
    expect(link('Add hall')?.getAttribute('href')).toBe('/admin/halls/new')
    expect(link('Edit Hall 2')?.getAttribute('href')).toBe('/admin/halls/h2')
    expect(link('Duplicate Hall 2')?.getAttribute('href')).toBe('/admin/halls/new?from=h2')
    expect(link('Edit Dorada')?.getAttribute('href')).toBe('/admin/halls/h3')
  })

  test('a list that cannot be loaded says so and can be tried again', async () => {
    const list = vi.spyOn(hallsApi, 'list').mockRejectedValue(new TypeError('offline'))
    kit.render(
      <MemoryRouter>
        <HallsPage />
      </MemoryRouter>,
    )
    expect(kit.container.querySelector('[role="status"]')?.textContent).toBe('Loading halls…')
    await settle()
    expect(alertText()).toContain(t.errors.offline)
    list.mockResolvedValue([fresh])
    await click(button(kit.container, t.errors.retry))
    await settle()
    expect(items()).toHaveLength(1)
  })
})

describe('deleting', () => {
  test('is offered only for a hall whose plan is not locked', async () => {
    await renderPage(used, fresh)
    expect(hasButton('Delete Dorada')).toBe(true)
    expect(hasButton('Delete Hall 2')).toBe(false)
  })

  test('asks first, then deletes and reads the list again', async () => {
    const list = await renderPage(used, fresh)
    const remove = vi.spyOn(hallsApi, 'remove').mockResolvedValue(undefined)
    const confirm = vi.spyOn(window, 'confirm').mockReturnValueOnce(false).mockReturnValueOnce(true)

    await click(button(kit.container, 'Delete Dorada'))
    expect(confirm).toHaveBeenCalledWith('Delete "Dorada"? This cannot be undone.')
    expect(remove).not.toHaveBeenCalled()

    list.mockResolvedValue([used])
    await click(button(kit.container, 'Delete Dorada'))
    await settle()
    expect(remove).toHaveBeenCalledWith('h3')
    expect(items()).toHaveLength(1)
  })
})

describe('deactivating and activating', () => {
  test('deactivating asks first and says that scheduled screenings go on', async () => {
    await renderPage(used)
    const deactivate = vi.spyOn(hallsApi, 'deactivate').mockResolvedValue({ ...used, active: false })
    const confirm = vi.spyOn(window, 'confirm').mockReturnValueOnce(false).mockReturnValueOnce(true)

    await click(button(kit.container, 'Deactivate Hall 2'))
    expect(confirm).toHaveBeenCalledWith(
      'Deactivate "Hall 2"? It will no longer be offered for new screenings. Those already scheduled go on as normal.',
    )
    expect(deactivate).not.toHaveBeenCalled()
    await click(button(kit.container, 'Deactivate Hall 2'))
    expect(deactivate).toHaveBeenCalledWith('h2')
  })

  test('activating does not ask', async () => {
    await renderPage(used, closed)
    const activate = vi.spyOn(hallsApi, 'activate').mockResolvedValue({ ...closed, active: true })
    const confirm = vi.spyOn(window, 'confirm')
    await click(button(kit.container, 'Activate Hall 4'))
    expect(confirm).not.toHaveBeenCalled()
    expect(activate).toHaveBeenCalledWith('h4')
  })

  test('a change refreshes the public halls and the screenings too', async () => {
    const list = await renderPage(used, closed)
    kit.client.setQueryData(queryKeys.auditoriums, [])
    kit.client.setQueryData(queryKeys.adminScreenings('2026-12-23'), [])
    vi.spyOn(hallsApi, 'activate').mockResolvedValue({ ...closed, active: true })
    list.mockResolvedValue([used, { ...closed, active: true }])
    await click(button(kit.container, 'Activate Hall 4'))
    await settle()
    expect(hasButton('Deactivate Hall 4')).toBe(true)
    expect(kit.client.getQueryState(queryKeys.auditoriums)?.isInvalidated).toBe(true)
    expect(kit.client.getQueryState(queryKeys.adminScreenings('2026-12-23'))?.isInvalidated).toBe(true)
  })

  test('while a change is on its way no other can start', async () => {
    await renderPage(used, fresh, closed)
    vi.spyOn(hallsApi, 'activate').mockReturnValue(new Promise(() => {}))
    await click(button(kit.container, 'Activate Hall 4'))
    for (const name of ['Activate Hall 4', 'Deactivate Hall 2', 'Delete Dorada']) {
      expect(button(kit.container, name).disabled, name).toBe(true)
    }
  })
})

describe('the focus', () => {
  // A browser takes the focus off a button that is disabled or removed; jsdom does it only for a removed one.
  const press = async (name: string) => {
    button(kit.container, name).focus()
    await click(button(kit.container, name))
    await settle()
  }

  test('goes to the heading after deleting a hall', async () => {
    const list = await renderPage(used, fresh)
    vi.spyOn(window, 'confirm').mockReturnValue(true)
    vi.spyOn(hallsApi, 'remove').mockResolvedValue(undefined)
    list.mockResolvedValue([used])
    await press('Delete Dorada')
    expect(document.activeElement?.id).toBe('halls-heading')
  })

  test('comes back to the button of the hall after closing or opening it', async () => {
    const list = await renderPage(used, closed)
    vi.spyOn(hallsApi, 'activate').mockImplementation(async () => {
      ;(document.activeElement as HTMLElement).blur()
      return { ...closed, active: true }
    })
    list.mockResolvedValue([used, { ...closed, active: true }])
    await press('Activate Hall 4')
    expect(document.activeElement?.getAttribute('aria-label')).toBe('Deactivate Hall 4')
  })

  test('stays in the card when a refusal takes the button away', async () => {
    const list = await renderPage(used, fresh)
    vi.spyOn(window, 'confirm').mockReturnValue(true)
    vi.spyOn(hallsApi, 'remove').mockRejectedValue(new ApiError(409, 'English', { reason: 'has_screenings' }))
    list.mockResolvedValue([used, { ...fresh, planLocked: true }])
    await press('Delete Dorada')
    expect(document.activeElement?.getAttribute('aria-label')).toBe('Deactivate Dorada')
  })

  test('is not taken from somebody who moved on meanwhile', async () => {
    const list = await renderPage(used, closed)
    const edit = link('Edit Hall 2')!
    vi.spyOn(hallsApi, 'activate').mockImplementation(async () => {
      edit.focus()
      return { ...closed, active: true }
    })
    list.mockResolvedValue([used, { ...closed, active: true }])
    await press('Activate Hall 4')
    expect(document.activeElement).toBe(edit)
  })
})

describe('refusals', () => {
  test('a refusal shows its text and reads the list again', async () => {
    const list = await renderPage(used, fresh)
    vi.spyOn(window, 'confirm').mockReturnValue(true)
    vi.spyOn(hallsApi, 'remove').mockRejectedValue(new ApiError(409, 'English', { reason: 'has_screenings' }))
    list.mockResolvedValue([used, { ...fresh, planLocked: true, upcomingScreenings: 1 }])

    await click(button(kit.container, 'Delete Dorada'))
    await settle()
    expect(alertText()).toBe(
      'Dorada: This hall has or had screenings, so its plan cannot change and it cannot be deleted. You can deactivate it.',
    )
    expect(hasButton('Delete Dorada')).toBe(false)
  })

  test('the text is in the card of its hall, or above the list when that hall is gone', async () => {
    const list = await renderPage(used, fresh)
    vi.spyOn(window, 'confirm').mockReturnValue(true)
    const remove = vi.spyOn(hallsApi, 'remove')
    remove.mockRejectedValue(new ApiError(409, 'English', { reason: 'last_active' }))
    await click(button(kit.container, 'Delete Dorada'))
    await settle()
    expect(items()[0].querySelector('[role="alert"]')).toBeNull()
    expect(items()[1].querySelector('[role="alert"]')?.textContent).toBe(
      'Dorada: The cinema needs at least one active hall.',
    )

    remove.mockRejectedValue(new ApiError(404, 'Hall not found.'))
    list.mockResolvedValue([used])
    await click(button(kit.container, 'Delete Dorada'))
    await settle()
    expect(items()).toHaveLength(1)
    expect(alertText()).toBe('Dorada: This hall no longer exists.')
  })

  test('the buttons stay blocked until the list has been read again', async () => {
    const list = await renderPage(used, fresh)
    vi.spyOn(window, 'confirm').mockReturnValue(true)
    vi.spyOn(hallsApi, 'remove').mockRejectedValue(new ApiError(409, 'English', { reason: 'has_screenings' }))
    let answer!: (halls: AdminHall[]) => void
    list.mockReturnValue(new Promise((resolve) => (answer = resolve)))

    await click(button(kit.container, 'Delete Dorada'))
    await settle()
    expect(button(kit.container, 'Deactivate Hall 2').disabled).toBe(true)
    await act(async () => answer([used, fresh]))
    await settle()
    expect(button(kit.container, 'Deactivate Hall 2').disabled).toBe(false)
  })

  test('the text goes away with the next change', async () => {
    await renderPage(used, closed)
    vi.spyOn(window, 'confirm').mockReturnValue(true)
    vi.spyOn(hallsApi, 'deactivate').mockRejectedValue(new ApiError(409, 'English', { reason: 'last_active' }))
    vi.spyOn(hallsApi, 'activate').mockResolvedValue({ ...closed, active: true })
    await click(button(kit.container, 'Deactivate Hall 2'))
    await settle()
    expect(alertText()).toBe('Hall 2: The cinema needs at least one active hall.')
    await click(button(kit.container, 'Activate Hall 4'))
    await settle()
    expect(alertText()).toBeUndefined()
  })
})
