// @vitest-environment jsdom
import { act } from 'react'
import { afterEach, beforeEach, describe, expect, test, vi } from 'vitest'
import { t } from '../../i18n'
import { activityKeys } from '../../lib/activity'
import { ApiError } from '../../lib/api'
import { usersApi, type AdminUser, type AdminUserPage, type UserListParams } from '../../lib/users'
import { button, click, field, mountAdmin, setValue } from './adminTestKit'
import { UsersPage } from './UsersPage'

const ana: AdminUser = {
  id: 'u1',
  displayName: 'Ana García',
  email: 'ana@cine.es',
  role: 'validator',
  active: true,
  createdAt: '2026-12-31T23:30:00Z',
  lastSeenAt: null,
  locked: null,
}
const me: AdminUser = {
  ...ana,
  id: 'u2',
  displayName: 'Daniel Ruiz',
  email: 'daniel@cine.es',
  role: 'admin',
  lastSeenAt: '2026-07-01T10:05:00Z',
  locked: 'self',
}
const demo: AdminUser = { ...ana, id: 'u3', displayName: 'Sara Núñez', email: 'sara@seatline.dev', locked: 'demo' }
const off: AdminUser = { ...ana, id: 'u4', displayName: 'Luis Gil', email: 'luis@cine.es', role: 'customer', active: false }

const page = (users: AdminUser[], total = users.length, number = 1): AdminUserPage => ({
  users,
  total,
  page: number,
  pageSize: 50,
})

let kit: ReturnType<typeof mountAdmin>
beforeEach(() => {
  HTMLDialogElement.prototype.showModal = function () {
    this.setAttribute('open', '')
  }
  HTMLDialogElement.prototype.close = function () {
    this.removeAttribute('open')
  }
  kit = mountAdmin()
  vi.spyOn(console, 'error').mockImplementation(() => {})
})
afterEach(() => {
  vi.useRealTimers()
  kit.unmount()
  vi.restoreAllMocks()
})

/** The query client reports a result one timer after it arrives, so one tick is not enough. */
async function settle() {
  for (let i = 0; i < 2; i++) await act(() => new Promise<void>((resolve) => setTimeout(resolve, 0)))
}
const text = () => kit.container.textContent ?? ''
const alertText = () => kit.container.querySelector('[role="alert"]')?.textContent
const dialog = () => kit.container.querySelector('dialog')
/** The table row of an account (the phone cards render the same data). */
const row = (name: string) => {
  const match = [...kit.container.querySelectorAll('tbody tr')].find((tr) => tr.textContent?.includes(name))
  if (!match) throw new Error(`No row "${name}"`)
  return match as HTMLTableRowElement
}

async function renderPage(answer: AdminUserPage | ((params: UserListParams) => AdminUserPage)) {
  const list = vi
    .spyOn(usersApi, 'list')
    .mockImplementation(async (params) => (typeof answer === 'function' ? answer(params) : answer))
  kit.render(<UsersPage />)
  await settle()
  return list
}

describe('the list', () => {
  test('a row shows the name, email, role, state, creation date and last access in cinema time', async () => {
    await renderPage(page([ana, me, off]))
    const cells = [...row('Ana García').querySelectorAll('td')].map((td) => td.textContent)
    expect(cells.slice(0, 6)).toEqual(['Ana García', 'ana@cine.es', 'Door staff', 'Active', '1 Jan 2027', 'Never'])
    expect(row('Daniel Ruiz').textContent).toContain('1 Jul 2026, 12:05')
    expect(row('Luis Gil').textContent).toContain('Deactivated')
  })

  test('your own account and a demo account say why they have no buttons', async () => {
    await renderPage(page([me, demo, ana]))
    expect(row('Daniel Ruiz').textContent).toContain('Your account')
    expect(row('Daniel Ruiz').querySelector('button')).toBeNull()
    expect(row('Sara Núñez').textContent).toContain('Demo account')
    expect(row('Sara Núñez').querySelector('button')).toBeNull()
    expect(row('Ana García').querySelectorAll('button')).toHaveLength(2)
  })

  test('typing in the search asks once, 300 ms after the last key, from page 1', async () => {
    const list = await renderPage((params) => page([ana], 51, params.page))
    await click(button(kit.container, t.users.next))
    list.mockClear()

    vi.useFakeTimers()
    const search = field(kit.container, t.users.search)
    setValue(search, 'an')
    await act(() => vi.advanceTimersByTimeAsync(200))
    setValue(search, 'ana')
    await act(() => vi.advanceTimersByTimeAsync(299))
    expect(list).not.toHaveBeenCalled()
    await act(() => vi.advanceTimersByTimeAsync(1))

    expect(list.mock.calls).toEqual([[{ search: 'ana', role: '', page: 1 }]])
  })

  test('the role filter returns to page 1', async () => {
    const list = await renderPage((params) => page([ana], 51, params.page))
    await click(button(kit.container, t.users.next))
    setValue(field(kit.container, t.users.role), 'validator')
    await settle()
    expect(list).toHaveBeenLastCalledWith({ search: '', role: 'validator', page: 1 })
  })

  test('no results shows a message and a button that clears the search and the role', async () => {
    const list = await renderPage((params) => (params.role ? page([]) : page([ana])))
    setValue(field(kit.container, t.users.role), 'customer')
    await settle()
    expect(text()).toContain(t.users.noResults)

    vi.useFakeTimers()
    setValue(field(kit.container, t.users.search), 'zzz')
    await act(() => vi.advanceTimersByTimeAsync(300))
    vi.useRealTimers()
    await click(button(kit.container, t.users.clearFilters))
    await settle()

    expect(field(kit.container, t.users.search).value).toBe('')
    expect(field(kit.container, t.users.role).value).toBe('')
    expect(text()).toContain('Ana García')
    expect(list).not.toHaveBeenCalledWith({ search: 'zzz', role: '', page: 1 })
  })

  test('with 51 accounts Next and Previous move between pages and stop at the ends', async () => {
    const list = await renderPage((params) => page(params.page === 2 ? [off] : [ana], 51, params.page))
    expect(button(kit.container, t.users.previous).disabled).toBe(true)
    expect(button(kit.container, t.users.next).disabled).toBe(false)
    expect(text()).toContain(t.users.pageOf(1, 2))

    await click(button(kit.container, t.users.next))
    await settle()
    expect(list).toHaveBeenLastCalledWith({ search: '', role: '', page: 2 })
    expect(text()).toContain('Luis Gil')
    expect(button(kit.container, t.users.next).disabled).toBe(true)

    await click(button(kit.container, t.users.previous))
    expect(text()).toContain('Ana García')
    expect(button(kit.container, t.users.previous).disabled).toBe(true)
  })

  test('one page of accounts has no page buttons', async () => {
    await renderPage(page([ana]))
    expect(text()).not.toContain(t.users.next)
  })

  test('the previous page stays on screen while the next one loads', async () => {
    const list = await renderPage((params) => page([ana], 51, params.page))
    list.mockReturnValue(new Promise(() => {}))
    await click(button(kit.container, t.users.next))
    expect(text()).toContain('Ana García')
    expect(text()).not.toContain(t.admin.loading)
  })

  test('a change that leaves the page past the end goes to the last page', async () => {
    let total = 51
    const list = await renderPage((params) =>
      page(params.page === 2 ? (total === 51 ? [off] : []) : [ana], total, params.page),
    )
    await click(button(kit.container, t.users.next))
    await settle()

    total = 50
    vi.spyOn(usersApi, 'activate').mockResolvedValue({ ...off, active: true })
    await click(button(kit.container, t.users.activateLabel('Luis Gil')))
    await settle()
    await settle()

    expect(list).toHaveBeenLastCalledWith({ search: '', role: '', page: 1 })
    expect(text()).toContain('Ana García')
  })

  test('a failed load offers to try again', async () => {
    vi.spyOn(usersApi, 'list').mockRejectedValue(new ApiError(500, 'boom'))
    kit.render(<UsersPage />)
    await settle()
    expect(alertText()).toContain(t.errors.server)
    expect(button(kit.container, t.errors.retry)).toBeTruthy()
  })
})

describe('adding staff', () => {
  async function openForm() {
    const list = await renderPage(page([ana]))
    await click(button(kit.container, t.users.add))
    return list
  }
  async function fill(password: string) {
    setValue(field(dialog()!, t.staffForm.name), 'Eva Sanz')
    setValue(field(dialog()!, t.staffForm.email), 'eva@cine.es')
    setValue(field(dialog()!, t.staffForm.password), password)
    await click(dialog()!.querySelector<HTMLButtonElement>('button[type="submit"]')!)
    await settle()
  }

  test('offers only the two staff roles and states the password rules', async () => {
    await openForm()
    const options = [...field(dialog()!, t.staffForm.role).querySelectorAll('option')].map((o) => o.value)
    expect(options).toEqual(['validator', 'admin'])
    const password = field(dialog()!, t.staffForm.password) as HTMLInputElement
    expect(password.type).toBe('password')
    expect(password.autocomplete).toBe('new-password')
    expect(dialog()!.textContent).toContain(t.staffForm.passwordHint)
  })

  test('a password without an upper-case letter is refused before sending', async () => {
    const create = vi.spyOn(usersApi, 'create')
    await openForm()
    await fill('alllowercase1')
    expect(create).not.toHaveBeenCalled()
    expect(dialog()!.textContent).toContain(t.staffForm.errors.password)
  })

  test('creating closes the dialog, reads the list and the activity again and forgets the password', async () => {
    const create = vi.spyOn(usersApi, 'create').mockResolvedValue(ana)
    const invalidate = vi.spyOn(kit.client, 'invalidateQueries')
    const list = await openForm()
    list.mockClear()
    await fill('Secreta1')

    expect(create).toHaveBeenCalledWith({
      displayName: 'Eva Sanz',
      email: 'eva@cine.es',
      password: 'Secreta1',
      role: 'validator',
    })
    expect(dialog()).toBeNull()
    expect(list).toHaveBeenCalledTimes(1)
    expect(invalidate).toHaveBeenCalledWith({ queryKey: activityKeys.all })
    await settle()
    expect(kit.client.getMutationCache().getAll()).toEqual([])
  })

  test('an email that already has an account says where to find it', async () => {
    vi.spyOn(usersApi, 'create').mockRejectedValue(new ApiError(409, 'taken', { reason: 'email_taken' }))
    const list = await openForm()
    list.mockClear()
    await fill('Secreta1')
    expect(dialog()!.querySelector('[role="alert"]')?.textContent).toBe(
      'An account with this email already exists. Find it in the list and change its role.',
    )
    expect(list).toHaveBeenCalledTimes(1)
  })
})

describe('changing a role', () => {
  async function openRole(user: AdminUser = ana) {
    const list = await renderPage(page([user]))
    await click(button(kit.container, t.users.changeRoleLabel(user.displayName)))
    return list
  }
  const select = () => field(dialog()!, t.roleForm.role)

  test('warns that the person is signed out, and Save waits for a different role', async () => {
    await openRole()
    expect(dialog()!.textContent).toContain(t.roleForm.signOutWarning('Ana García'))
    expect(dialog()!.textContent).not.toContain(t.roleForm.adminWarning)
    expect(select().value).toBe('validator')
    expect(button(dialog()!, t.roleForm.save).disabled).toBe(true)

    setValue(select(), 'customer')
    expect(button(dialog()!, t.roleForm.save).disabled).toBe(false)
    expect(dialog()!.textContent).not.toContain(t.roleForm.adminWarning)

    setValue(select(), 'admin')
    expect(dialog()!.textContent).toContain(t.roleForm.adminWarning)
  })

  test('saving sends the role and closes the dialog', async () => {
    const change = vi.spyOn(usersApi, 'changeRole').mockResolvedValue({ ...ana, role: 'admin' })
    const invalidate = vi.spyOn(kit.client, 'invalidateQueries')
    const list = await openRole()
    list.mockClear()
    setValue(select(), 'admin')
    await click(button(dialog()!, t.roleForm.save))
    await settle()
    expect(change).toHaveBeenCalledWith('u1', 'admin')
    expect(dialog()).toBeNull()
    expect(list).toHaveBeenCalledTimes(1)
    expect(invalidate).toHaveBeenCalledWith({ queryKey: activityKeys.all })
  })

  test('a refusal shows its message and the list is read again', async () => {
    vi.spyOn(usersApi, 'changeRole').mockRejectedValue(new ApiError(409, 'no', { reason: 'demo_account' }))
    const list = await openRole()
    list.mockClear()
    setValue(select(), 'customer')
    await click(button(dialog()!, t.roleForm.save))
    await settle()
    expect(dialog()!.querySelector('[role="alert"]')?.textContent).toBe(t.users.refusals.demo_account)
    expect(list).toHaveBeenCalledTimes(1)
  })
})

describe('turning an account off and on', () => {
  test('deactivating asks first, and refusing sends nothing', async () => {
    const confirm = vi.spyOn(window, 'confirm').mockReturnValue(false)
    const deactivate = vi.spyOn(usersApi, 'deactivate')
    await renderPage(page([ana]))
    await click(button(kit.container, t.users.deactivateLabel('Ana García')))
    expect(confirm).toHaveBeenCalledWith(
      'Deactivate the account of Ana García? They will be signed out and will not be able to sign in. Their tickets stay valid.',
    )
    expect(deactivate).not.toHaveBeenCalled()
  })

  test('confirming deactivates and reads the list and the activity again', async () => {
    vi.spyOn(window, 'confirm').mockReturnValue(true)
    const deactivate = vi.spyOn(usersApi, 'deactivate').mockResolvedValue({ ...ana, active: false })
    const invalidate = vi.spyOn(kit.client, 'invalidateQueries')
    const list = await renderPage(page([ana]))
    list.mockClear()
    await click(button(kit.container, t.users.deactivateLabel('Ana García')))
    await settle()
    expect(deactivate).toHaveBeenCalledWith('u1')
    expect(list).toHaveBeenCalledTimes(1)
    expect(invalidate).toHaveBeenCalledWith({ queryKey: activityKeys.all })
  })

  test('activating does not ask', async () => {
    const confirm = vi.spyOn(window, 'confirm')
    const activate = vi.spyOn(usersApi, 'activate').mockResolvedValue({ ...off, active: true })
    await renderPage(page([off]))
    await click(button(kit.container, t.users.activateLabel('Luis Gil')))
    expect(confirm).not.toHaveBeenCalled()
    expect(activate).toHaveBeenCalledWith('u4')
  })

  test.each([
    [new ApiError(409, 'no', { reason: 'own_account' }), t.users.refusals.own_account],
    [new ApiError(404, 'Account not found.', { title: 'Account not found.' }), t.errors.notFound],
  ])('a refusal (%s) shows its message and the list is read again', async (error, message) => {
    vi.spyOn(usersApi, 'activate').mockRejectedValue(error)
    const list = await renderPage(page([off]))
    list.mockClear()
    await click(button(kit.container, t.users.activateLabel('Luis Gil')))
    await settle()
    expect(alertText()).toBe(message)
    expect(list).toHaveBeenCalledTimes(1)
  })
})
