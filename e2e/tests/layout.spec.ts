import { expect, test, type Page } from '@playwright/test'
import { accounts, apiLogin, createMovie, createScreening, daysBetween, demoPassword, madridDay } from './support'

const WIDTH = 375
const longTitle = 'The Unbelievably Extraordinary Voyage Of Captain Longname II'

test.use({ viewport: { width: WIDTH, height: 812 } })

async function expectNoHorizontalOverflow(page: Page, where: string) {
  const scrollWidth = await page.evaluate(() => document.documentElement.scrollWidth)
  expect(scrollWidth, `${where} is wider than ${WIDTH} px`).toBeLessThanOrEqual(WIDTH)
}

/** Every element inside `selector` ends within the viewport, and the container itself does not scroll sideways. */
async function expectFitsTheViewport(page: Page, selector: string, where: string) {
  const { right, sideways } = await page.locator(selector).evaluate((root) => {
    let right = root.getBoundingClientRect().right
    for (const element of root.querySelectorAll('*')) right = Math.max(right, element.getBoundingClientRect().right)
    return { right, sideways: root.scrollWidth - root.clientWidth }
  })
  expect(right, `${where} reaches past ${WIDTH} px`).toBeLessThanOrEqual(WIDTH)
  expect(sideways, `${where} scrolls sideways`).toBeLessThanOrEqual(0)
}

async function signIn(page: Page, email: string) {
  await page.goto('/login')
  await expect(page.getByRole('heading', { level: 1, name: 'Sign in' })).toBeVisible()
  await page.getByLabel('Email').fill(email)
  await page.getByLabel('Password').fill(demoPassword)
  await page.getByRole('button', { name: 'Sign in' }).click()
  await expect(page.getByRole('heading', { level: 1, name: 'My account' })).toBeVisible()
}

async function settled(page: Page) {
  await expect(page.getByText(/^Loading/)).toHaveCount(0)
  // Let fonts and the first paint land before measuring.
  await page.evaluate(() => document.fonts.ready)
}

test('no page overflows at 375 px', async ({ page, request }) => {
  expect(longTitle).toHaveLength(60)
  const adminToken = await apiLogin(request, accounts.admin)
  const movieId = await createMovie(request, adminToken, longTitle)
  // Three hours out, so it never overlaps the purchase spec's screening in Hall 1.
  const screeningId = await createScreening(request, adminToken, movieId, 180)

  // Late in the evening that is already tomorrow: open the billboard on the screening's day, and wait for its title.
  const now = Date.now()
  const dayIndex = daysBetween(madridDay(new Date(now)), madridDay(new Date(now + 180 * 60_000)))
  await page.goto('/')
  await expect(page.getByRole('heading', { level: 1 })).toBeVisible()
  await page.getByRole('group', { name: 'Choose a day' }).getByRole('button').nth(dayIndex).click()
  await expect(page.getByRole('heading', { name: longTitle })).toBeVisible()
  await settled(page)
  await expectNoHorizontalOverflow(page, 'home with the long title')

  await page.goto(`/screenings/${screeningId}`)
  await expect(page.getByRole('heading', { level: 1, name: longTitle })).toBeVisible()
  await expect(page.getByRole('button', { name: /available$/ }).first()).toBeVisible()
  await settled(page)
  await expectNoHorizontalOverflow(page, 'screening')

  await page.goto('/login')
  await expect(page.getByRole('heading', { level: 1, name: 'Sign in' })).toBeVisible()
  await expectNoHorizontalOverflow(page, 'login')

  // The customer holds two seats and opens the phone bar's sheet of ticket types and discount code.
  await signIn(page, accounts.customer)
  await page.goto(`/screenings/${screeningId}`)
  await expect(page.getByRole('heading', { level: 1, name: longTitle })).toBeVisible()
  const free = page.getByRole('button', { name: /available$/ })
  await free.first().click()
  await free.first().click()
  await expect(page.getByRole('button', { name: /chosen$/ })).toHaveCount(2)
  await page.getByRole('button', { name: 'Continue' }).click()
  await page.getByRole('button', { name: 'Ticket types and discount' }).click()
  await expect(page.getByRole('combobox', { name: /^Ticket type for Row/ })).toHaveCount(2)
  await page.getByRole('combobox', { name: /^Ticket type for Row/ }).nth(1).selectOption({ label: 'Reduced' })
  // A code that does not exist, so the rejection line shows too.
  await page.getByRole('textbox', { name: 'Discount code' }).fill('NOSUCHCODE2026XYZ')
  await page.getByRole('button', { name: 'Apply' }).click()
  await expect(page.getByRole('alert').filter({ hasText: 'That code doesn’t exist.' })).toBeVisible()
  await settled(page)
  await expectNoHorizontalOverflow(page, 'purchase sheet')
  await expectFitsTheViewport(page, 'section.sticky', 'purchase sheet')

  // Signed in as the box office, whose session survives each navigation (a reload restores it).
  await page.evaluate(() => localStorage.clear())
  await signIn(page, accounts.admin)

  await page.goto('/tickets')
  await expect(page.getByRole('heading', { level: 1, name: 'My tickets' })).toBeVisible()
  await settled(page)
  await expectNoHorizontalOverflow(page, 'my tickets')

  // The overview shows its empty state here: this stack has no past sales to chart.
  for (const tab of ['overview', 'movies', 'screenings', 'halls', 'occupancy', 'sales', 'tariffs', 'coupons']) {
    await page.goto(`/admin/${tab}`)
    await expect(page.getByRole('heading', { level: 1, name: 'Box office' })).toBeVisible()
    await settled(page)
    await expectNoHorizontalOverflow(page, `admin ${tab}`)
  }

  // The editor with the widest plan: only the plan's own box scrolls sideways, and its cells can be hit with a finger.
  await page.goto('/admin/halls/new')
  await page.getByLabel('Columns').fill('30')
  await page.getByLabel('Rows').fill('20')
  const lastCell = page.getByRole('button', { name: 'Row T, seat 29, standard' })
  await expect(lastCell).toBeAttached()
  await settled(page)
  await expectNoHorizontalOverflow(page, 'hall editor')
  const cell = (await lastCell.boundingBox())!
  expect(cell.width, 'the width of a cell').toBeGreaterThanOrEqual(24)
  expect(cell.height, 'the height of a cell').toBeGreaterThanOrEqual(24)
  await lastCell.scrollIntoViewIfNeeded()
  await expect(lastCell).toBeInViewport()
  expect(await page.evaluate(() => window.scrollX), 'the page scrolled sideways').toBe(0)

  // The new-coupon dialog's two-field rows must fit the phone.
  await page.goto('/admin/coupons')
  await expect(page.getByRole('heading', { level: 1, name: 'Box office' })).toBeVisible()
  await page.getByRole('button', { name: 'Add coupon' }).click()
  await expect(page.getByRole('dialog')).toBeVisible()
  await settled(page)
  await expectNoHorizontalOverflow(page, 'new coupon dialog')
  await expectFitsTheViewport(page, 'dialog[open]', 'new coupon dialog')
  await page.keyboard.press('Escape')

  // The 60-character title shows on the movies tab: it must wrap, not push the page wide.
  await page.goto('/admin/movies')
  await expect(page.getByText(longTitle).first()).toBeVisible()
  await expectNoHorizontalOverflow(page, 'admin movies with the long title')
})

/** How far each text that is exactly `text` reaches past the padding edge of its column, in px. Fails without any. */
function overhang(page: Page, text: string) {
  return page.locator('main').evaluate((main, text) => {
    const past: number[] = []
    for (const element of main.querySelectorAll('*')) {
      if (element.children.length > 0 || element.textContent !== text || !element.getClientRects().length) continue
      let column = element.parentElement!
      while (getComputedStyle(column).display === 'inline') column = column.parentElement!
      const words = document.createRange()
      words.selectNodeContents(element)
      past.push(Math.round(words.getBoundingClientRect().right - column.getBoundingClientRect().right))
    }
    if (past.length === 0) throw new Error(`Nothing on the page is exactly "${text}"`)
    return past
  }, text)
}

test('a hall name of 40 characters without spaces stays in its column', async ({ page, request }) => {
  const longHall = 'Auditorioprincipaldelteatromunicipal2026'
  expect(longHall).toHaveLength(40)
  const adminToken = await apiLogin(request, accounts.admin)
  const movieId = await createMovie(request, adminToken, 'An Extraordinarily Long Hall')
  // Twenty hours out: clear of the other specs' screenings in Hall 1.
  const startsInMinutes = 1200
  const screeningId = await createScreening(request, adminToken, movieId, startsInMinutes)
  const day = madridDay(new Date(Date.now() + startsInMinutes * 60_000))

  // The real answers of the screening's day, with the long name in place of Hall 1's: no hall is left behind.
  await page.route(/\/api\/(admin\/(screenings|occupancy|sales)\?|screenings\/)/, async (route) => {
    const url = new URL(route.request().url())
    if (url.searchParams.has('date')) url.searchParams.set('date', day)
    const response = await route.fetch({ url: url.href })
    await route.fulfill({ response, body: (await response.text()).replaceAll('"Hall 1"', JSON.stringify(longHall)) })
  })

  await signIn(page, accounts.admin)
  for (const path of ['/admin/screenings', '/admin/occupancy', '/admin/sales', `/screenings/${screeningId}`]) {
    for (const width of [WIDTH, 768, 1024]) {
      await page.setViewportSize({ width, height: 812 })
      await page.goto(path)
      await expect(page.getByText(longHall, { exact: true }).filter({ visible: true }).first()).toBeVisible()
      await settled(page)
      const pageWidth = await page.evaluate(() => document.documentElement.scrollWidth)
      expect.soft(pageWidth, `${path} is wider than ${width} px`).toBeLessThanOrEqual(width)
      for (const past of await overhang(page, longHall)) {
        expect.soft(past, `the hall name on ${path} at ${width} px`).toBeLessThanOrEqual(0)
      }
    }
  }
  // The page can still be asking for something, which would fail once the test is over.
  await page.unrouteAll({ behavior: 'ignoreErrors' })
})

test.describe('in Spanish, whose texts are longer', () => {
  const width = 1024
  test.use({ locale: 'es-ES', viewport: { width, height: 812 } })

  test('the table of screenings fits the narrowest page that shows it', async ({ page, request }) => {
    const adminToken = await apiLogin(request, accounts.admin)
    const movieId = await createMovie(request, adminToken, 'La última sesión del verano')
    // Twenty-two hours out: clear of the other specs' screenings in Hall 1.
    const startsInMinutes = 1320
    await createScreening(request, adminToken, movieId, startsInMinutes)
    const day = madridDay(new Date(Date.now() + startsInMinutes * 60_000))
    await page.route(/\/api\/admin\/screenings\?/, (route) => {
      const url = new URL(route.request().url())
      url.searchParams.set('date', day)
      return route.continue({ url: url.href })
    })

    await page.goto('/login')
    await page.getByLabel('Correo electrónico').fill(accounts.admin)
    await page.getByLabel('Contraseña').fill(demoPassword)
    await page.getByRole('button', { name: 'Iniciar sesión' }).click()
    await expect(page.getByRole('heading', { level: 1, name: 'Mi cuenta' })).toBeVisible()

    await page.goto('/admin/screenings')
    const row = page.getByRole('row').filter({ hasText: 'La última sesión del verano' })
    await expect(row).toBeVisible()
    await expect(row.getByRole('cell', { name: 'Sala 1', exact: true })).toBeVisible()
    await page.evaluate(() => document.fonts.ready)
    const pageWidth = await page.evaluate(() => document.documentElement.scrollWidth)
    expect(pageWidth, `the page is wider than ${width} px`).toBeLessThanOrEqual(width)
    const [table, main] = await Promise.all([page.getByRole('table').boundingBox(), page.locator('main').boundingBox()])
    expect(table!.x + table!.width, 'the table reaches past the page').toBeLessThanOrEqual(main!.x + main!.width)
    await page.unrouteAll({ behavior: 'ignoreErrors' })
  })
})
