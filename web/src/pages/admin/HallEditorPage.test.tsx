// @vitest-environment jsdom
import { act, useState } from 'react'
import { BrowserRouter, Link, MemoryRouter, Route, Routes } from 'react-router'
import { afterEach, beforeEach, describe, expect, test, vi } from 'vitest'
import { AuthContext, type AuthContextValue } from '../../auth/context'
import { ApiError } from '../../lib/api'
import { draftKey } from '../../lib/hallDraft'
import { hallQueryKeys, hallsApi, type AdminHall } from '../../lib/halls'
import { button, click, field, mountAdmin, setValue } from './adminTestKit'
import { HallEditorPage } from './HallEditorPage'

const fresh: AdminHall = {
  id: 'h4',
  name: 'Hall 4',
  plan: ['SSS', 'SSS'],
  capacity: 6,
  active: true,
  upcomingScreenings: 0,
  planLocked: false,
}
const locked: AdminHall = { ...fresh, planLocked: true }
const OFFLINE = 'Couldn’t reach Seatline. Check your connection and try again.'
const auth: AuthContextValue = {
  status: 'authenticated',
  user: { id: 'ana', email: 'ana@seatline.dev', displayName: 'Ana', roles: ['admin'] },
  login: () => Promise.reject(new Error('not here')),
  logout: () => Promise.resolve(),
  retry: async () => {},
  hasRole: () => true,
}
const LEAVE = 'Leave without saving? Your changes to this hall will be lost.'

let kit: ReturnType<typeof mountAdmin>
beforeEach(() => {
  sessionStorage.clear()
  kit = mountAdmin()
  vi.spyOn(console, 'error').mockImplementation(() => {})
  vi.spyOn(hallsApi, 'list').mockResolvedValue([fresh, { ...fresh, id: 'h1', name: 'Hall 1' }])
  vi.spyOn(hallsApi, 'get').mockResolvedValue(fresh)
})
afterEach(() => {
  kit.unmount()
  vi.restoreAllMocks()
})

async function settle() {
  for (let i = 0; i < 3; i++) await act(() => new Promise<void>((resolve) => setTimeout(resolve, 0)))
}

function Pages() {
  const [user, setUser] = useState(auth.user!)
  return (
    <AuthContext value={{ ...auth, user }}>
      <button type="button" onClick={() => setUser({ ...user, id: 'eva' })}>
        Become Eva
      </button>
      <a href="#main">Skip</a>
      <Link to="/tickets">Tickets</Link>
      <Link to="/account">Account</Link>
      <Routes>
        <Route path="/admin/halls" element={<p>The list</p>} />
        <Route path="/admin/halls/new" element={<HallEditorPage />} />
        <Route path="/admin/halls/:id" element={<HallEditorPage />} />
        <Route path="*" element={<p>Elsewhere</p>} />
      </Routes>
    </AuthContext>
  )
}

async function open(address: string, state?: unknown) {
  const [pathname, search = ''] = address.split('?')
  kit.render(
    <MemoryRouter initialEntries={[{ pathname, search: search && `?${search}`, state }]}>
      <Pages />
    </MemoryRouter>,
  )
  await settle()
}

const text = () => kit.container.textContent ?? ''
const alertText = () => kit.container.querySelector('[role="alert"]')?.textContent
const link = (name: string) =>
  [...kit.container.querySelectorAll('a')].find((a) => (a.getAttribute('aria-label') ?? a.textContent) === name)
const hasButton = (name: string) => [...kit.container.querySelectorAll('button')].some((b) => b.textContent === name)
const cellAt = (line: number, column: number) =>
  kit.container.querySelector<SVGGElement>(`[data-line="${line}"][data-column="${column}"]`)!
/** The plan on the screen, read from its cells. */
const drawing = () => {
  const lines: string[] = []
  for (const cell of kit.container.querySelectorAll('[data-line]')) {
    const line = Number(cell.getAttribute('data-line'))
    const name = cell.getAttribute('aria-label')!
    lines[line] = (lines[line] ?? '') + (name.endsWith('empty') ? '_' : name.endsWith('accessible') ? 'A' : 'S')
  }
  return lines
}
const paint = async (line: number, column: number, tool = 'Empty') => {
  await click(field(kit.container, tool))
  act(() => void cellAt(line, column).dispatchEvent(new MouseEvent('click', { bubbles: true, cancelable: true })))
}
const press = async (name: string) => {
  await click(button(kit.container, name))
  await settle()
}
const conflict = (reason: string) => new ApiError(409, 'English', { reason })

describe('a new hall', () => {
  test('starts with eight rows of twelve seats and is created with its name and drawing', async () => {
    const create = vi.spyOn(hallsApi, 'create').mockResolvedValue(fresh)
    await open('/admin/halls/new')
    expect(drawing()).toEqual(Array(8).fill('SSSSSS_SSSSSS'))
    expect(text()).toContain('96 seats')
    setValue(field(kit.container, 'Rows'), '1')
    setValue(field(kit.container, 'Columns'), '3')
    await paint(0, 1)
    setValue(field(kit.container, 'Name'), 'sala 9')
    await press('Add hall')
    expect(create).toHaveBeenCalledWith({ name: 'sala 9', plan: ['S_S'] })
    expect(text()).toContain('The list')
  })

  test('needs a name of 1 to 40 characters without the spaces around it', async () => {
    const create = vi.spyOn(hallsApi, 'create').mockResolvedValue(fresh)
    await open('/admin/halls/new')
    setValue(field(kit.container, 'Name'), '   ')
    await press('Add hall')
    expect(text()).toContain('Enter a name')
    expect(document.activeElement).toBe(field(kit.container, 'Name'))
    setValue(field(kit.container, 'Name'), 'x'.repeat(41))
    await settle()
    expect(text()).toContain('Name must be 40 characters or fewer')
    expect(create).not.toHaveBeenCalled()
    setValue(field(kit.container, 'Name'), ` ${'x'.repeat(40)} `)
    await press('Add hall')
    expect(create).toHaveBeenCalledTimes(1)
  })

  test('is not saved without seats or with more than 400, and says why', async () => {
    await open('/admin/halls/new')
    setValue(field(kit.container, 'Rows'), '20')
    setValue(field(kit.container, 'Columns'), '30')
    expect(text()).toContain('The plan has 580 seats and can have at most 400.')
    expect(button(kit.container, 'Add hall').disabled).toBe(true)
    setValue(field(kit.container, 'Rows'), '1')
    expect(button(kit.container, 'Add hall').disabled).toBe(false)
  })
})

describe('editing', () => {
  test('sends the new drawing with the name as stored, and goes back to the list', async () => {
    const update = vi.spyOn(hallsApi, 'update').mockResolvedValue(fresh)
    await open('/admin/halls/h4')
    expect(text()).toContain('Edit Hall 4')
    await paint(0, 0, 'Accessible')
    await press('Save changes')
    expect(update).toHaveBeenCalledWith('h4', { name: 'Hall 4', plan: ['ASS', 'SSS'] })
    expect(text()).toContain('The list')
  })

  test('a hall that is read again keeps what was typed and drawn, and brings what was not touched', async () => {
    await open('/admin/halls/h4')
    const now = { ...fresh, name: 'Hall 7', plan: ['S'], capacity: 1 }
    await act(async () => kit.client.setQueryData(hallQueryKeys.detail('h4'), now))
    await settle()
    expect(field(kit.container, 'Name').value).toBe('Hall 7')
    expect(drawing()).toEqual(['S'])

    setValue(field(kit.container, 'Name'), 'Dorada')
    await paint(0, 0, 'Accessible')
    await act(async () => kit.client.setQueryData(hallQueryKeys.detail('h4'), { ...fresh, upcomingScreenings: 2 }))
    await settle()
    expect(field(kit.container, 'Name').value).toBe('Dorada')
    expect(drawing()).toEqual(['A'])
  })

  test('a locked plan is read-only with the reason and Duplicate, and the name can still change', async () => {
    vi.mocked(hallsApi.get).mockResolvedValue(locked)
    const update = vi.spyOn(hallsApi, 'update').mockResolvedValue(locked)
    await open('/admin/halls/h4')
    expect(text()).toContain('This hall has or had screenings, so its plan cannot change. Duplicate it')
    expect(kit.container.querySelector('input[type="radio"]')).toBeNull()
    expect(link('Duplicate Hall 4')?.getAttribute('href')).toBe('/admin/halls/new?from=h4')
    setValue(field(kit.container, 'Name'), 'Dorada')
    await press('Save changes')
    expect(update).toHaveBeenCalledWith('h4', { name: 'Dorada', plan: fresh.plan })
  })

  test('with upcoming screenings the name is text with the reason, and there is nothing to save', async () => {
    vi.mocked(hallsApi.get).mockResolvedValue({ ...locked, upcomingScreenings: 1 })
    await open('/admin/halls/h4')
    expect(kit.container.querySelector('input')).toBeNull()
    expect(kit.container.querySelector('dd')?.textContent).toBe('Hall 4')
    expect(text()).toContain('This hall has upcoming screenings, so its name cannot change until they are over.')
    expect(hasButton('Save changes')).toBe(false)
    expect(link('Back to halls')).toBeDefined()
  })

  test('an unknown hall says so and links to the list', async () => {
    vi.mocked(hallsApi.get).mockRejectedValue(new ApiError(404, 'Hall not found.'))
    await open('/admin/halls/nope')
    expect(alertText()).toBe('This hall no longer exists.')
    expect(link('Back to halls')?.getAttribute('href')).toBe('/admin/halls')
  })

  test('a hall that cannot be loaded can be tried again', async () => {
    vi.mocked(hallsApi.get).mockRejectedValueOnce(new ApiError(500, 'x'))
    await open('/admin/halls/h4')
    // One retry is made before giving up.
    await act(() => new Promise<void>((resolve) => setTimeout(resolve, 1100)))
    expect(drawing()).toEqual(fresh.plan)
  })
})

describe('duplicating', () => {
  test('starts with the plan and the first free name', async () => {
    const create = vi.spyOn(hallsApi, 'create').mockResolvedValue(fresh)
    await open('/admin/halls/new?from=h4')
    expect(field(kit.container, 'Name').value).toBe('Hall 2')
    expect(drawing()).toEqual(fresh.plan)
    await press('Add hall')
    expect(create).toHaveBeenCalledWith({ name: 'Hall 2', plan: fresh.plan })
  })

  test('the name proposed stays when the halls are read again', async () => {
    await open('/admin/halls/new?from=h4')
    await act(async () => kit.client.setQueryData(hallQueryKeys.list, [fresh]))
    await settle()
    expect(field(kit.container, 'Name').value).toBe('Hall 2')
  })

  test('of an unknown hall says so', async () => {
    vi.mocked(hallsApi.get).mockRejectedValue(new ApiError(404, 'Hall not found.'))
    await open('/admin/halls/new?from=nope')
    expect(alertText()).toBe('This hall no longer exists.')
  })
})

describe('a save that fails', () => {
  test('keeps the name and the drawing and shows the reason of each refusal', async () => {
    await open('/admin/halls/h4')
    setValue(field(kit.container, 'Name'), 'Hall 1')
    await paint(1, 1)
    const update = vi.spyOn(hallsApi, 'update')
    for (const [error, reason] of [
      [conflict('name_taken'), 'Another hall already has this name.'],
      [new TypeError('Failed to fetch'), OFFLINE],
    ] as const) {
      update.mockRejectedValue(error)
      await press('Save changes')
      expect(alertText()).toBe(reason)
      expect(field(kit.container, 'Name').value).toBe('Hall 1')
      expect(drawing()).toEqual(['SSS', 'S_S'])
    }
  })

  test('because somebody deleted the hall: Duplicate takes the drawing, and there is no Save', async () => {
    const confirm = vi.spyOn(window, 'confirm').mockReturnValue(false)
    await open('/admin/halls/h4')
    await paint(1, 1)
    vi.spyOn(hallsApi, 'update').mockRejectedValue(new ApiError(404, 'Hall not found.'))
    vi.mocked(hallsApi.get).mockRejectedValue(new ApiError(404, 'Hall not found.'))
    await press('Save changes')
    expect(alertText()).toBe('This hall no longer exists.')
    expect(hasButton('Save changes')).toBe(false)
    expect(document.activeElement).toBe(link('Duplicate Hall 4'))
    await click(link('Duplicate Hall 4')!)
    await settle()
    expect(confirm).not.toHaveBeenCalled()
    expect(text()).toContain('New hall')
    expect(drawing()).toEqual(['SSS', 'S_S'])
  })

  test('says so at once when the browser knows it has no connection', async () => {
    const { onlineManager } = await import('@tanstack/react-query')
    await open('/admin/halls/h4')
    onlineManager.setOnline(false)
    try {
      vi.spyOn(hallsApi, 'update').mockRejectedValue(new TypeError('Failed to fetch'))
      await press('Save changes')
      expect(alertText()).toBe(OFFLINE)
    } finally {
      onlineManager.setOnline(true)
    }
  })

  test('a name or a plan the server does not accept gets our text, not its English', async () => {
    await open('/admin/halls/h4')
    const errors = { Name: ['Name cannot contain invisible characters.'], Plan: ['The plan can only contain S.'] }
    vi.spyOn(hallsApi, 'update').mockRejectedValue(new ApiError(400, 'English', { errors }))
    await press('Save changes')
    const name = field(kit.container, 'Name')
    expect(document.getElementById(name.getAttribute('aria-describedby')!)?.textContent).toBe(
      'This name has invisible characters. Delete it and type it again',
    )
    expect(document.activeElement).toBe(name)
    expect(alertText()).toBe('The plan was not accepted. Check its size and its seats and try again.')
    expect(text()).not.toContain('cannot contain')
  })

  test('gives the focus back to the button', async () => {
    await open('/admin/halls/h4')
    // jsdom leaves the focus on a disabled button; a browser does not.
    vi.spyOn(hallsApi, 'update').mockImplementation(async () => {
      await new Promise((resolve) => setTimeout(resolve, 20))
      ;(document.activeElement as HTMLElement).blur()
      throw conflict('name_taken')
    })
    button(kit.container, 'Save changes').focus()
    await press('Save changes')
    await act(() => new Promise<void>((resolve) => setTimeout(resolve, 40)))
    expect(document.activeElement).toBe(button(kit.container, 'Save changes'))
  })

  test('because the hall got its first screening: Duplicate takes the drawing to a new hall', async () => {
    const confirm = vi.spyOn(window, 'confirm').mockReturnValue(false)
    const create = vi.spyOn(hallsApi, 'create').mockResolvedValue(fresh)
    await open('/admin/halls/h4')
    await paint(1, 1)
    vi.spyOn(hallsApi, 'update').mockRejectedValue(conflict('has_screenings'))
    vi.mocked(hallsApi.get).mockResolvedValue({ ...locked, upcomingScreenings: 1 })
    await press('Save changes')
    expect(alertText()).toContain('This hall has or had screenings')
    expect(text()).toContain('Duplicate it to keep your drawing in a new hall.')
    expect(drawing()).toEqual(['SSS', 'S_S'])
    expect(kit.container.querySelector('input[type="radio"]')).toBeNull()

    await click(link('Duplicate Hall 4')!)
    await settle()
    expect(confirm).not.toHaveBeenCalled()
    expect(drawing()).toEqual(['SSS', 'S_S'])
    expect(field(kit.container, 'Name').value).toBe('Hall 2')

    // It is still unsaved work.
    await click(link('Tickets')!)
    expect(confirm).toHaveBeenCalledWith(LEAVE)
    await press('Add hall')
    expect(create).toHaveBeenCalledWith({ name: 'Hall 2', plan: ['SSS', 'S_S'] })
  })
})

test('while it is being saved the drawing does not change', async () => {
  await open('/admin/halls/h4')
  vi.spyOn(hallsApi, 'update').mockReturnValue(new Promise(() => {}))
  await press('Save changes')
  await paint(0, 0)
  expect(drawing()).toEqual(fresh.plan)
  expect(button(kit.container, 'Saving…').disabled).toBe(true)
})

test('two submits at once send one request', async () => {
  const create = vi.spyOn(hallsApi, 'create').mockResolvedValue(fresh)
  await open('/admin/halls/new?from=h4')
  const form = kit.container.querySelector('form')!
  await act(async () => {
    for (let i = 0; i < 2; i++) form.dispatchEvent(new Event('submit', { bubbles: true, cancelable: true }))
  })
  await settle()
  expect(create).toHaveBeenCalledTimes(1)
})

test('the spaces inside a name count once, as in the server', async () => {
  const create = vi.spyOn(hallsApi, 'create').mockResolvedValue(fresh)
  await open('/admin/halls/new')
  const name = `${'x'.repeat(20)}     ${'y'.repeat(19)}`
  setValue(field(kit.container, 'Name'), name)
  await press('Add hall')
  expect(create).toHaveBeenCalledWith(expect.objectContaining({ name }))
})

test('an accent typed apart counts as one letter with it, as in the server', async () => {
  const create = vi.spyOn(hallsApi, 'create').mockResolvedValue(fresh)
  await open('/admin/halls/new')
  setValue(field(kit.container, 'Name'), 'e\u0301'.repeat(40))
  await press('Add hall')
  expect(create).toHaveBeenCalledTimes(1)
})

describe('a draft kept in the tab', () => {
  const KEY = draftKey('ana', '/admin/halls/h4')
  const keep = (draft: unknown, key = KEY) => sessionStorage.setItem(key, JSON.stringify(draft))

  test('comes back, and discarding it goes back to the saved hall', async () => {
    keep({ name: 'Dorada', plan: ['A_'] })
    await open('/admin/halls/h4')
    expect(drawing()).toEqual(['A_'])
    expect(text()).toContain('Your unsaved drawing was recovered.')
    await press('Discard it')
    expect(drawing()).toEqual(fresh.plan)
    expect(field(kit.container, 'Name').value).toBe('Hall 4')
    expect(text()).not.toContain('recovered')
    expect(sessionStorage.getItem(KEY)).toBeNull()
    expect(document.activeElement?.tagName).toBe('H2')
  })

  test('a new hall goes back to the first plan', async () => {
    keep({ plan: ['A_'] }, draftKey('ana', '/admin/halls/new'))
    await open('/admin/halls/new')
    expect(drawing()).toEqual(['A_'])
    await press('Discard it')
    expect(drawing()).toHaveLength(8)
  })

  test('with only a name says so, and a hall read again does not replace it', async () => {
    keep({ name: 'Dorada' })
    await open('/admin/halls/h4')
    expect(text()).toContain('Your unsaved name was recovered.')
    await act(async () => kit.client.setQueryData(hallQueryKeys.detail('h4'), { ...fresh, name: 'Hall 7' }))
    await settle()
    expect(field(kit.container, 'Name').value).toBe('Dorada')
  })

  test('is forgotten when somebody confirms that they leave, and not when they stay', async () => {
    const confirm = vi.spyOn(window, 'confirm').mockReturnValue(false)
    await open('/admin/halls/h4')
    await paint(0, 0)
    await click(link('Tickets')!)
    expect(JSON.parse(sessionStorage.getItem(KEY)!)).toMatchObject({ plan: ['_SS', 'SSS'] })
    confirm.mockReturnValue(true)
    await click(link('Tickets')!)
    await settle()
    expect(sessionStorage).toHaveLength(0)
  })

  test('that is not a plan is ignored', async () => {
    keep({ plan: ['<b>'] })
    await open('/admin/halls/h4')
    expect(drawing()).toEqual(fresh.plan)
    expect(text()).not.toContain('recovered')
  })

  test('of a hall that was deleted meanwhile can still be duplicated', async () => {
    keep({ plan: ['A_'] })
    vi.mocked(hallsApi.get).mockRejectedValue(new ApiError(404, 'Hall not found.'))
    await open('/admin/halls/h4')
    expect(alertText()).toBe('This hall no longer exists.')
    await click(link('Duplicate')!)
    await settle()
    expect(drawing()).toEqual(['A_'])
  })

  test('without storage the editor works the same', async () => {
    vi.stubGlobal('sessionStorage', undefined)
    try {
      await open('/admin/halls/h4')
      await paint(0, 0)
      expect(drawing()).toEqual(['_SS', 'SSS'])
    } finally {
      vi.unstubAllGlobals()
    }
  })
})

test('a drawing on its way to a copy is safe while the halls load or fail', async () => {
  const confirm = vi.spyOn(window, 'confirm').mockReturnValue(false)
  vi.mocked(hallsApi.get).mockResolvedValue(locked)
  sessionStorage.setItem(draftKey('ana', '/admin/halls/h4'), JSON.stringify({ plan: ['A_'] }))
  await open('/admin/halls/h4')
  let fail!: (error: Error) => void
  vi.mocked(hallsApi.list).mockReturnValue(new Promise((_, reject) => (fail = reject)))
  await click(link('Duplicate Hall 4')!)
  await settle()
  const COPY = draftKey('ana', '/admin/halls/new?from=h4')
  await click(link('Tickets')!)
  expect(confirm).toHaveBeenCalledTimes(1)
  expect(JSON.parse(sessionStorage.getItem(COPY)!)).toMatchObject({ plan: ['A_'] })

  await act(async () => fail(new TypeError('offline')))
  await settle()
  expect(alertText()).toContain(OFFLINE)
  await click(link('Tickets')!)
  expect(confirm).toHaveBeenCalledTimes(2)
  vi.mocked(hallsApi.list).mockResolvedValue([])
  await press('Try again')
  expect(drawing()).toEqual(['A_'])
})

describe('a hall that changed after the draft was started', () => {
  const KEY = draftKey('ana', '/admin/halls/h4')
  const CHANGED = 'The hall has changed since then; if you discard yours, you will see it as it is now.'
  const reopen = async (now: AdminHall) => {
    kit.unmount()
    kit = mountAdmin()
    vi.mocked(hallsApi.get).mockResolvedValue(now)
    await open('/admin/halls/h4')
  }

  test('is told with the draft, and discarding shows it', async () => {
    await open('/admin/halls/h4')
    await paint(0, 0)
    await reopen({ ...fresh, plan: ['SS'] })
    expect(drawing()).toEqual(['_SS', 'SSS'])
    expect(text()).toContain(CHANGED)
    // Drawing on does not make the draft start from the hall of now.
    await paint(0, 1)
    await reopen({ ...fresh, plan: ['SS'] })
    expect(text()).toContain(CHANGED)
    await press('Discard it')
    expect(drawing()).toEqual(['SS'])
    expect(text()).not.toContain(CHANGED)
  })

  test('is told for another name too, and not when it is the same hall', async () => {
    await open('/admin/halls/h4')
    await paint(0, 0)
    await reopen(fresh)
    expect(text()).toContain('Your unsaved drawing was recovered.')
    expect(text()).not.toContain(CHANGED)
    await reopen({ ...fresh, name: 'Hall 7' })
    expect(text()).toContain(CHANGED)
  })

  test('is told every time a draft with only a name comes back', async () => {
    await open('/admin/halls/h4')
    setValue(field(kit.container, 'Name'), 'Dorada')
    await settle()
    for (let i = 0; i < 3; i++) {
      await reopen({ ...fresh, plan: ['SS'] })
      expect(field(kit.container, 'Name').value).toBe('Dorada')
      expect(text()).toContain(CHANGED)
    }
  })

  test('a recovered name that the hall has by now is no longer a draft', async () => {
    await open('/admin/halls/h4')
    setValue(field(kit.container, 'Name'), 'Dorada')
    await settle()
    await reopen({ ...fresh, name: 'Dorada' })
    expect(text()).not.toContain('recovered')
    expect(sessionStorage.getItem(KEY)).toBeNull()
  })

  test('counts from the first change, whatever is read while drawing', async () => {
    await open('/admin/halls/h4')
    await paint(0, 0)
    const now = { ...fresh, plan: ['SS'] }
    await act(async () => kit.client.setQueryData(hallQueryKeys.detail('h4'), now))
    await paint(0, 1)
    await reopen(now)
    expect(text()).toContain(CHANGED)
  })

  test('a draft that does not say where it started still comes back', async () => {
    for (const base of [undefined, 3, { name: 'Hall 4' }, { name: 'Hall 4', plan: ['X'] }]) {
      sessionStorage.setItem(KEY, JSON.stringify({ plan: ['A_'], base }))
      await reopen(fresh)
      expect(drawing()).toEqual(['A_'])
      expect(text()).not.toContain(CHANGED)
    }
  })
})

describe('leaving', () => {
  const unload = () => {
    const event = new Event('beforeunload', { cancelable: true })
    window.dispatchEvent(event)
    return event.defaultPrevented
  }
  /** A real traversal of the history, which jsdom does in a later task. */
  const back = async () => {
    await act(async () => {
      window.history.back()
      await new Promise((resolve) => setTimeout(resolve, 50))
    })
    await settle()
  }
  async function openInBrowser() {
    window.history.pushState(null, '', '/admin/halls')
    kit.render(
      <BrowserRouter>
        <Link to="/admin/halls/h4">Open</Link>
        <Pages />
      </BrowserRouter>,
    )
    await click(link('Open')!)
    await settle()
    expect(drawing()).toEqual(fresh.plan)
  }

  test('without changes asks nothing', async () => {
    const confirm = vi.spyOn(window, 'confirm')
    await open('/admin/halls/h4')
    expect(unload()).toBe(false)
    await click(link('Cancel')!)
    expect(text()).toContain('The list')
    expect(confirm).not.toHaveBeenCalled()
  })

  test('with changes asks first, by any link and when the tab closes', async () => {
    const confirm = vi.spyOn(window, 'confirm').mockReturnValue(false)
    await open('/admin/halls/h4')
    await paint(0, 0)
    expect(unload()).toBe(true)
    await click(link('Cancel')!)
    await click(link('Tickets')!)
    expect(confirm.mock.calls).toEqual([[LEAVE], [LEAVE]])
    expect(drawing()).toEqual(['_SS', 'SSS'])
    confirm.mockReturnValue(true)
    await click(link('Tickets')!)
    expect(text()).toContain('Elsewhere')
    expect(unload()).toBe(false)
  })

  test('a name typed is a change too, and one put back is not', async () => {
    await open('/admin/halls/h4')
    setValue(field(kit.container, 'Name'), 'Dorada')
    expect(unload()).toBe(true)
    setValue(field(kit.container, 'Name'), 'Hall 4')
    expect(unload()).toBe(false)
  })

  test('after saving asks nothing', async () => {
    const confirm = vi.spyOn(window, 'confirm')
    vi.spyOn(hallsApi, 'update').mockResolvedValue(fresh)
    await open('/admin/halls/h4')
    await paint(0, 0)
    await press('Save changes')
    expect(text()).toContain('The list')
    expect(confirm).not.toHaveBeenCalled()
    expect(unload()).toBe(false)
  })

  test('with the back button of the browser asks once, and staying keeps the address and the drawing', async () => {
    const confirm = vi.spyOn(window, 'confirm').mockReturnValue(false)
    await openInBrowser()
    await paint(0, 0)
    for (let times = 1; times <= 2; times++) {
      await back()
      expect(confirm).toHaveBeenCalledTimes(times)
      expect(window.location.pathname).toBe('/admin/halls/h4')
      expect(drawing()).toEqual(['_SS', 'SSS'])
    }
    confirm.mockReturnValue(true)
    await back()
    expect(confirm).toHaveBeenCalledTimes(3)
    expect(window.location.pathname).toBe('/admin/halls')
    expect(text()).toContain('The list')
  })

  test('staying after a jump over entries numbered twice keeps the address', async () => {
    vi.spyOn(window, 'confirm').mockReturnValue(false)
    await openInBrowser()
    // The router starts counting again after an entry that is not its own.
    for (const name of ['Skip', 'Tickets', 'Account', 'Open']) {
      await click(link(name)!)
      await settle()
    }
    await paint(0, 0)
    await act(async () => {
      window.history.go(-5)
      await new Promise((resolve) => setTimeout(resolve, 400))
    })
    expect(window.location.pathname).toBe('/admin/halls/h4')
    expect(drawing()).toEqual(['_SS', 'SSS'])
  })

  test('staying after a jump that cannot be undone keeps the address, and asks the next time', async () => {
    const confirm = vi.spyOn(window, 'confirm').mockReturnValue(false)
    await openInBrowser()
    // As after a jump: the entry says it is further on than it is.
    window.history.replaceState({ ...window.history.state, idx: 50 }, '')
    await paint(0, 0)
    for (let times = 1; times <= 2; times++) {
      await act(async () => {
        window.history.back()
        await new Promise((resolve) => setTimeout(resolve, 400))
      })
      expect(confirm).toHaveBeenCalledTimes(times)
      expect(window.location.pathname).toBe('/admin/halls/h4')
    }
  })

  test('soon after staying, the address of the next page is not touched', async () => {
    const confirm = vi.spyOn(window, 'confirm').mockReturnValue(false)
    await openInBrowser()
    window.history.replaceState({ ...window.history.state, idx: 50 }, '')
    await paint(0, 0)
    await back()
    confirm.mockReturnValue(true)
    await click(link('Tickets')!)
    await act(() => new Promise<void>((resolve) => setTimeout(resolve, 400)))
    expect(text()).toContain('Elsewhere')
    expect(window.location.pathname).toBe('/tickets')
  })

  test('a save that ends while the question is open goes to the list, page and address', async () => {
    let saved!: (hall: AdminHall) => void
    vi.spyOn(hallsApi, 'update').mockReturnValue(new Promise((resolve) => (saved = resolve)))
    const confirm = vi.spyOn(window, 'confirm').mockImplementation(() => {
      saved(fresh)
      return false
    })
    await openInBrowser()
    await paint(0, 0)
    await press('Save changes')
    await back()
    await act(() => new Promise<void>((resolve) => setTimeout(resolve, 300)))
    expect(confirm).toHaveBeenCalledTimes(1)
    expect(text()).toContain('The list')
    expect(window.location.pathname).toBe('/admin/halls')
    expect(unload()).toBe(false)
  })

  describe.each(['working', 'blocked'])('a copy with a carried drawing, storage %s', (storage) => {
    const COPY = '/admin/halls/new'
    const carry = async () => {
      if (storage === 'blocked') vi.stubGlobal('sessionStorage', undefined)
      vi.mocked(hallsApi.get).mockResolvedValue(fresh)
      await openInBrowser()
      await paint(0, 0)
      vi.spyOn(hallsApi, 'update').mockRejectedValue(conflict('has_screenings'))
      vi.mocked(hallsApi.get).mockResolvedValue(locked)
      await press('Save changes')
      await click(link('Duplicate Hall 4')!)
      await settle()
      expect(window.location.pathname).toBe(COPY)
      expect(drawing()).toEqual(['_SS', 'SSS'])
      expect(text()).not.toContain('recovered')
    }
    const expectSavedPlan = () => {
      expect(window.location.pathname).toBe(COPY)
      expect(drawing()).toEqual(fresh.plan)
      if (storage === 'working') expect(sessionStorage).toHaveLength(0)
    }
    afterEach(() => vi.unstubAllGlobals())

    test('Back after a confirmed leave does not bring it', async () => {
      vi.spyOn(window, 'confirm').mockReturnValue(true)
      await carry()
      await click(link('Tickets')!)
      await settle()
      await back()
      expectSavedPlan()
    })

    test('Back after a save that ended later does not bring it', async () => {
      let saved!: (hall: AdminHall) => void
      vi.spyOn(hallsApi, 'create').mockReturnValue(new Promise((resolve) => (saved = resolve)))
      vi.spyOn(window, 'confirm').mockReturnValue(true)
      await carry()
      await press('Add hall')
      await click(link('Tickets')!)
      await settle()
      await act(async () => saved(fresh))
      await settle()
      expect(window.location.pathname).toBe('/tickets')
      await back()
      expectSavedPlan()
    })

    test('another person on the same page does not see it', async () => {
      await carry()
      await press('Become Eva')
      expect(drawing()).toEqual(fresh.plan)
      if (storage === 'working') {
        expect(Object.keys(sessionStorage)).toEqual([draftKey('ana', '/admin/halls/new?from=h4')])
      }
    })
  })

  test('the skip link stays on the page and keeps the drawing', async () => {
    const confirm = vi.spyOn(window, 'confirm').mockReturnValue(false)
    await openInBrowser()
    await paint(0, 0)
    await click(link('Skip')!)
    await settle()
    expect(window.location.hash).toBe('#main')
    await back()
    expect(confirm).not.toHaveBeenCalled()
    expect(drawing()).toEqual(['_SS', 'SSS'])
    await back()
    expect(confirm).toHaveBeenCalledTimes(1)
    expect(window.location.pathname).toBe('/admin/halls/h4')
  })
})
