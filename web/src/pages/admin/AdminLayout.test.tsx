// @vitest-environment jsdom
import { focusManager } from '@tanstack/react-query'
import { act } from 'react'
import { MemoryRouter } from 'react-router'
import { afterEach, beforeEach, expect, test, vi } from 'vitest'
import { t } from '../../i18n'
import { adminEmailsApi } from '../../lib/adminEmails'
import { mountAdmin } from './adminTestKit'
import { AdminLayout } from './AdminLayout'

let kit: ReturnType<typeof mountAdmin>
beforeEach(() => {
  kit = mountAdmin()
})
afterEach(() => {
  kit.unmount()
  vi.restoreAllMocks()
})

async function tabs(failedNotices: number) {
  vi.spyOn(adminEmailsApi, 'count').mockResolvedValue({ failedNotices })
  await act(async () => {
    kit.render(
      <MemoryRouter initialEntries={['/admin/overview']}>
        <AdminLayout />
      </MemoryRouter>,
    )
  })
  await act(async () => {
    await new Promise((resolve) => setTimeout(resolve, 0))
  })
  return [...kit.container.querySelectorAll('nav a')]
}

test('the Emails tab comes right after Activity and shows the failed-notice count', async () => {
  const links = await tabs(2)
  const names = links.map((a) => a.getAttribute('href'))
  expect(names.indexOf('/admin/emails')).toBe(names.indexOf('/admin/activity') + 1)
  await vi.waitFor(() => expect(links[names.indexOf('/admin/emails')].textContent).toBe(`${t.admin.emails} (2)`))
})

test('the Emails tab shows no number when nothing failed', async () => {
  const links = await tabs(0)
  const email = links.find((a) => a.getAttribute('href') === '/admin/emails')!
  expect(email.textContent).toBe(t.admin.emails)
})

test('the count is read again when the window regains focus', async () => {
  await tabs(1)
  const count = vi.mocked(adminEmailsApi.count)
  const before = count.mock.calls.length
  await act(async () => {
    focusManager.setFocused(false)
    focusManager.setFocused(true)
  })
  await vi.waitFor(() => expect(count.mock.calls.length).toBeGreaterThan(before))
})
