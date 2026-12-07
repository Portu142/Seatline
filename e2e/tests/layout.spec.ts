import { expect, test, type Page } from '@playwright/test'
import { accounts, apiLogin, createMovie, createScreening, demoPassword } from './support'

const WIDTH = 375
const longTitle = 'The Unbelievably Extraordinary Voyage Of Captain Longname II'

test.use({ viewport: { width: WIDTH, height: 812 } })

async function expectNoHorizontalOverflow(page: Page, where: string) {
  const scrollWidth = await page.evaluate(() => document.documentElement.scrollWidth)
  expect(scrollWidth, `${where} is wider than ${WIDTH} px`).toBeLessThanOrEqual(WIDTH)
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
  // Three hours out, so it never overlaps the purchase spec's screening in the one hall.
  const screeningId = await createScreening(request, adminToken, movieId, 180)

  await page.goto('/')
  await expect(page.getByRole('heading', { level: 1 })).toBeVisible()
  await settled(page)
  await expectNoHorizontalOverflow(page, 'home')

  await page.goto(`/screenings/${screeningId}`)
  await expect(page.getByRole('heading', { level: 1, name: longTitle })).toBeVisible()
  await expect(page.getByRole('button', { name: /available$/ }).first()).toBeVisible()
  await settled(page)
  await expectNoHorizontalOverflow(page, 'screening')

  await page.goto('/login')
  await expect(page.getByRole('heading', { level: 1, name: 'Sign in' })).toBeVisible()
  await expectNoHorizontalOverflow(page, 'login')

  // Signed in as the box office, whose session survives each navigation (a reload restores it).
  await page.getByLabel('Email').fill(accounts.admin)
  await page.getByLabel('Password').fill(demoPassword)
  await page.getByRole('button', { name: 'Sign in' }).click()
  await expect(page.getByRole('heading', { level: 1, name: 'My account' })).toBeVisible()

  await page.goto('/tickets')
  await expect(page.getByRole('heading', { level: 1, name: 'My tickets' })).toBeVisible()
  await settled(page)
  await expectNoHorizontalOverflow(page, 'my tickets')

  for (const tab of ['movies', 'screenings', 'occupancy', 'sales']) {
    await page.goto(`/admin/${tab}`)
    await expect(page.getByRole('heading', { level: 1, name: 'Box office' })).toBeVisible()
    await settled(page)
    await expectNoHorizontalOverflow(page, `admin ${tab}`)
  }

  // The 60-character title shows on the movies tab: it must wrap, not push the page wide.
  await page.goto('/admin/movies')
  await expect(page.getByText(longTitle).first()).toBeVisible()
  await expectNoHorizontalOverflow(page, 'admin movies with the long title')
})
