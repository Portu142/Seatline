// @vitest-environment jsdom
import { act } from 'react'
import { afterEach, beforeEach, expect, test, vi } from 'vitest'
import { DOOR_DATABASE } from '../lib/offlineDoor/idbStore'
import { isListToForget, listForgotten, markListToForget } from '../lib/offlineDoor/marks'
import { memoryStore } from '../lib/offlineDoor/memoryStore'
import { forgetList, forgetMarkedList } from '../lib/offlineDoor/phone'
import { createDoorSession } from '../lib/offlineDoor/session'
import { codeOf, dayList, EVENING, scan } from '../lib/offlineDoor/testKit'
import { thisPhone } from '../lib/offlineDoor/thisPhone'
import { button, mountAdmin, until } from '../pages/admin/adminTestKit'
import { AuthProvider } from './AuthContext'
import { useAuth } from './useAuth'

const databases = vi.fn(async () => [{ name: DOOR_DATABASE, version: 1 }])
let kit: ReturnType<typeof mountAdmin>
let store: ReturnType<typeof memoryStore>

beforeEach(async () => {
  store = memoryStore()
  thisPhone.session = createDoorSession(store)
  const { turn } = await store.beginList()
  await store.saveList(await dayList(), 0, turn, Date.parse((await dayList()).asOf))
  const { id } = (await store.scanIdFor(codeOf(1), EVENING)) as { id: string }
  await store.admit(scan(1, id))
  vi.stubGlobal('indexedDB', { databases })
  localStorage.setItem('seatline.refreshToken', 'old')
  kit = mountAdmin()
})
afterEach(() => {
  kit.unmount()
  localStorage.clear()
  vi.unstubAllGlobals()
  vi.restoreAllMocks()
})

const Status = () => <p>{useAuth().status}</p>
const answer = (status: number) => {
  vi.stubGlobal('fetch', async () => new Response('{}', { status }))
  kit.render(
    <AuthProvider>
      <Status />
    </AuthProvider>,
  )
}
const list = async () => store.readList(Date.parse((await dayList()).asOf))

test('a session that the server refuses takes the list off the phone, and leaves what waits', async () => {
  expect(await list()).not.toBeNull()
  answer(401)
  await until(() => expect(kit.container.textContent).toBe('anonymous'))
  await vi.waitFor(async () => expect(await list()).toBeNull())
  expect(await store.waiting()).toHaveLength(1)
})

test('a server that does not answer does not', async () => {
  answer(503)
  await until(() => expect(kit.container.textContent).toBe('offline'))
  await new Promise((resolve) => setTimeout(resolve, 50))
  expect(await list()).not.toBeNull()
})

const renewed = (roles: string[]) => {
  const until = new Date(Date.now() + 3_600_000).toISOString()
  const user = { id: 'sara-id', email: 'sara@seatline.dev', displayName: 'Sara', roles }
  const session = {
    accessToken: 'a',
    accessTokenExpiresAt: until,
    refreshToken: 'r',
    refreshTokenExpiresAt: until,
    user,
  }
  vi.stubGlobal('fetch', async () => new Response(JSON.stringify(session)))
  kit.render(
    <AuthProvider>
      <Status />
    </AuthProvider>,
  )
  return until
}

test('somebody whose door role was taken away takes the list off the phone, and leaves what waits', async () => {
  localStorage.setItem('seatline.doorStaff', '{"id":"sara-id"}')
  renewed(['customer'])
  await until(() => expect(kit.container.textContent).toBe('authenticated'))
  await vi.waitFor(async () => expect(await list()).toBeNull())
  expect(await store.waiting()).toHaveLength(1)
})

test('neither door staff nor somebody who never was take it', async () => {
  const forget = vi.spyOn(thisPhone.session, 'forgetList')
  for (const roles of [['admin'], ['customer']]) {
    localStorage.removeItem('seatline.doorStaff')
    if (roles[0] === 'admin') localStorage.setItem('seatline.doorStaff', '{"id":"sara-id"}')
    renewed(roles)
    await until(() => expect(kit.container.textContent).toBe('authenticated'))
    await new Promise((resolve) => setTimeout(resolve, 50))
    kit.unmount()
    kit = mountAdmin()
  }
  expect(forget).not.toHaveBeenCalled()
})

test('a browser that never had the door does not load its code', async () => {
  databases.mockResolvedValueOnce([])
  const forget = vi.spyOn(thisPhone.session, 'forgetList')
  answer(401)
  await until(() => expect(kit.container.textContent).toBe('anonymous'))
  await new Promise((resolve) => setTimeout(resolve, 50))
  expect(forget).not.toHaveBeenCalled()
})

test('the list of somebody who signed out as the page closed is deleted when the site opens', async () => {
  localStorage.removeItem('seatline.refreshToken')
  markListToForget()
  answer(503)
  await vi.waitFor(() => expect(isListToForget()).toBe(false))
  expect(await list()).toBeNull()
  expect(await store.waiting()).toHaveLength(1)
})

test('nothing of the door is loaded without a list to delete, nor is one deleted that another tab took care of', async () => {
  const { session } = thisPhone
  const forget = vi.spyOn(session, 'forgetList')
  const loaded = vi.spyOn(thisPhone, 'session', 'get').mockReturnValue(session)
  await forgetMarkedList()
  expect(loaded).not.toHaveBeenCalled()
  markListToForget()
  const forgetting = forgetMarkedList()
  listForgotten()
  await forgetting
  expect(loaded).toHaveBeenCalled()
  expect(forget).not.toHaveBeenCalled()
})

test('the list is deleted although the phone has no space to note that it has to be', async () => {
  vi.spyOn(Storage.prototype, 'setItem').mockImplementation(() => {
    throw new DOMException('Full.', 'QuotaExceededError')
  })
  await forgetList()
  expect(await list()).toBeNull()
  expect(await store.waiting()).toHaveLength(1)
})

test('started on another page with the server down, trying again at the door opens it for who is remembered', async () => {
  const staff = {
    id: 'sara-id',
    name: 'Sara',
    roles: ['validator'],
    until: new Date(Date.now() + 60_000).toISOString(),
  }
  localStorage.setItem('seatline.doorStaff', JSON.stringify(staff))
  const Person = () => {
    const { status, user, retry } = useAuth()
    return (
      <>
        <p>{`${status} ${user?.displayName}`}</p>
        <button onClick={() => void retry()}>Try again</button>
      </>
    )
  }
  vi.stubGlobal('fetch', async () => new Response('{}', { status: 503 }))
  kit.render(
    <AuthProvider>
      <Person />
    </AuthProvider>,
  )
  const shown = () => kit.container.querySelector('p')?.textContent
  await until(() => expect(shown()).toBe('offline undefined'))
  const tryAt = async (path: string) => {
    window.history.replaceState(null, '', path)
    act(() => button(kit.container, 'Try again').click())
    await act(() => new Promise((resolve) => setTimeout(resolve, 20)))
  }
  await tryAt('/tickets')
  expect(shown()).toBe('offline undefined')
  await tryAt('/door')
  expect(shown()).toBe('offline Sara')
  // Another page of theirs that asks again does not close the door.
  await tryAt('/tickets')
  expect(shown()).toBe('offline Sara')
  window.history.replaceState(null, '', '/')
})
