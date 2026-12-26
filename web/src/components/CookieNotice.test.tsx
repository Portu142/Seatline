// @vitest-environment jsdom
import { act } from 'react'
import { MemoryRouter } from 'react-router'
import { afterEach, beforeEach, expect, test } from 'vitest'
import { t } from '../i18n'
import { THEME_KEY } from '../lib/storageChoice'
import { button, mountAdmin } from '../pages/admin/adminTestKit'
import { CookiesPage } from '../pages/CookiesPage'
import { CookieNotice } from './CookieNotice'
import { ThemeToggle } from './ThemeToggle'

let kit: ReturnType<typeof mountAdmin>
beforeEach(() => {
  localStorage.clear()
  document.documentElement.dataset.theme = 'light'
  kit = mountAdmin()
})
afterEach(() => {
  kit.unmount()
  localStorage.clear()
})

const show = () =>
  kit.render(
    <MemoryRouter>
      <CookieNotice />
      <main id="main" tabIndex={-1}>
        <ThemeToggle />
        <CookiesPage />
      </main>
    </MemoryRouter>,
  )
const notice = () => kit.container.querySelector('#cookie-notice')
const toggleTheme = () => act(() => button(kit.container, t.layout.switchToDark).click())
const answer = (text: string) =>
  act(() => [...notice()!.closest('section')!.querySelectorAll('button')].find((b) => b.textContent === text)!.click())

test('until there is an answer it asks, and the theme is not kept', () => {
  show()
  expect(notice()).not.toBeNull()
  toggleTheme()
  expect(document.documentElement.dataset.theme).toBe('dark')
  expect(localStorage.length).toBe(0)
})

test('accepting keeps the theme on screen, also the one picked before, and gives the focus to the page', () => {
  show()
  toggleTheme()
  answer(t.cookies.accept)
  expect(notice()).toBeNull()
  expect(localStorage.getItem(THEME_KEY)).toBe('dark')
  expect(document.activeElement?.id).toBe('main')
})

test('with only what is needed the theme that was kept goes, and no other is', () => {
  localStorage.setItem(THEME_KEY, 'dark')
  show()
  answer(t.cookies.necessary)
  expect(notice()).toBeNull()
  expect(localStorage.getItem(THEME_KEY)).toBeNull()
  toggleTheme()
  expect(localStorage.getItem(THEME_KEY)).toBeNull()
})

test('the page of the cookies shows the answer and changes it', () => {
  show()
  const [necessary, all] = kit.container.querySelectorAll<HTMLInputElement>('input[type="radio"]')
  expect([necessary.checked, all.checked]).toEqual([false, false])
  act(() => all.click())
  expect(notice()).toBeNull()
  expect(all.checked).toBe(true)
  act(() => necessary.click())
  expect([necessary.checked, all.checked]).toEqual([true, false])
})
