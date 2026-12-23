// @vitest-environment jsdom
import { focusManager } from '@tanstack/react-query'
import { act } from 'react'
import { MemoryRouter } from 'react-router'
import { afterEach, beforeEach, expect, test, vi } from 'vitest'
import { t } from '../../i18n'
import { adminEmailsApi } from '../../lib/adminEmails'
import { click, mountAdmin } from './adminTestKit'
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

/** jsdom has no layout: a 300 px nav whose current tab starts 500 px into it, 60 px wide. */
function narrowNav() {
  let scrolled = 0
  Object.defineProperty(HTMLElement.prototype, 'scrollLeft', {
    configurable: true,
    get: () => scrolled,
    set: (value: number) => {
      scrolled = value
    },
  })
  vi.spyOn(HTMLElement.prototype, 'getBoundingClientRect').mockImplementation(function (this: HTMLElement) {
    const href = this.getAttribute('href')
    const start = href === '/admin/users' ? 500 : href === '/admin/overview' ? 0 : null
    const [left, right] = start === null ? [0, 300] : [start - scrolled, start + 60 - scrolled]
    return { left, right } as DOMRect
  })
  return () => scrolled
}

afterEach(() => {
  delete (HTMLElement.prototype as { scrollLeft?: number }).scrollLeft
})

test('the active tab is scrolled into the nav, on arrival and when the route changes', async () => {
  const scrolled = narrowNav()
  const links = await tabs(0)
  expect(scrolled()).toBe(0)
  const link = (href: string) => links.find((a) => a.getAttribute('href') === href) as HTMLElement
  await click(link('/admin/users'))
  expect(scrolled()).toBe(260)
  await click(link('/admin/overview'))
  expect(scrolled()).toBe(0)
})

test('only the nav scrolls: the page is left where it is', async () => {
  const scrolled = narrowNav()
  const intoView = vi.fn()
  HTMLElement.prototype.scrollIntoView = intoView
  const pageScroll = vi.spyOn(window, 'scrollTo')
  const links = await tabs(0)
  await click(links.find((a) => a.getAttribute('href') === '/admin/users') as HTMLElement)
  expect(scrolled()).toBe(260)
  expect(intoView).not.toHaveBeenCalled()
  expect(pageScroll).not.toHaveBeenCalled()
  delete (HTMLElement.prototype as { scrollIntoView?: unknown }).scrollIntoView
})

test('the Halls tab comes right after Screenings', async () => {
  const links = await tabs(0)
  const names = links.map((a) => a.getAttribute('href'))
  expect(names).toContain('/admin/halls')
  expect(names.indexOf('/admin/halls')).toBe(names.indexOf('/admin/screenings') + 1)
  expect(links[names.indexOf('/admin/halls')].textContent).toBe('Halls')
})
