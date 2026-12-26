// @vitest-environment jsdom
import { Suspense } from 'react'
import { afterEach, beforeEach, expect, test, vi } from 'vitest'
import { t } from '../i18n'
import { mountAdmin, until } from '../pages/admin/adminTestKit'
import { lazyPage } from './lazyPage'

let kit: ReturnType<typeof mountAdmin>
let logged: ReturnType<typeof vi.spyOn>
beforeEach(() => {
  kit = mountAdmin()
  logged = vi.spyOn(console, 'error').mockImplementation(() => {})
})
afterEach(() => {
  kit.unmount()
  vi.restoreAllMocks()
})
const open = (load: () => Promise<{ Page: () => string }>) => {
  const Page = lazyPage(load, 'Page')
  kit.render(
    <Suspense>
      <Page />
    </Suspense>,
  )
}
const text = () => kit.container.textContent

test('it shows the page', async () => {
  open(async () => ({ Page: () => 'the page' }))
  await until(() => expect(text()).toBe('the page'))
  expect(logged).not.toHaveBeenCalled()
})

// What Chrome, Firefox, Safari (twice) and Vite say.
for (const message of [
  'Failed to fetch dynamically imported module: https://seatline.test/assets/a.js',
  'error loading dynamically imported module: https://seatline.test/assets/a.js',
  'Importing a module script failed.',
  "'text/html' is not a valid JavaScript MIME type.",
  'Unable to preload CSS for /assets/a.css',
]) {
  test(`a file that did not arrive (${message.slice(0, 30)}): it says so and logs it`, async () => {
    const error = new TypeError(message)
    open(() => Promise.reject(error))
    await until(() => expect(text()).toContain(t.connection.missing))
    expect(text()).toContain(t.connection.title)
    expect(logged).toHaveBeenCalledWith(error)
  })
}

test('without a connection it is the connection', async () => {
  vi.spyOn(navigator, 'onLine', 'get').mockReturnValue(false)
  open(() => Promise.reject(new TypeError('Importing a module script failed.')))
  await until(() => expect(text()).toContain(t.connection.check))
})

test('an error of the page’s own code is not taken for one of the connection', async () => {
  const error = new TypeError('undefined is not a function')
  open(() => Promise.reject(error))
  await until(() => expect(text()).toContain(t.errors.generic))
  expect(text()).not.toContain(t.connection.missing)
  expect(logged).toHaveBeenCalledWith(error)
})
