import { expect, test } from '@playwright/test'
import { accounts, apiLogin, createMovie, createScreening, demoPassword } from './support'

test('admin sells two seats at the counter and finds the sale by its code', async ({ page, request }) => {
  const title = `E2E Counter ${Date.now()}`
  const adminToken = await apiLogin(request, accounts.admin)
  const movieId = await createMovie(request, adminToken, title)
  // Nine hours out: clear of the other specs' screenings in the one hall (10, 180, 300 and 420 minutes).
  await createScreening(request, adminToken, movieId, 540)

  await page.goto('/login')
  await page.getByLabel('Email').fill(accounts.admin)
  await page.getByLabel('Password').fill(demoPassword)
  await page.getByRole('button', { name: 'Sign in' }).click()
  await expect(page.getByRole('button', { name: 'Sign out' })).toBeVisible()

  await page.goto('/admin/sell')
  await expect(page.getByRole('heading', { name: 'Sell seats' })).toBeVisible()
  await page.getByRole('button', { name: new RegExp(title) }).click()

  const free = page.getByRole('button', { name: /available$/ })
  await free.first().click()
  await free.first().click()
  await expect(page.getByRole('button', { name: /chosen$/ })).toHaveCount(2)
  await page.getByRole('button', { name: 'Continue' }).click()
  await page.getByRole('button', { name: 'Paid in cash' }).click()

  const done = page.getByRole('status').filter({ hasText: /^Sale complete\. Purchase code / })
  await expect(done).toBeVisible({ timeout: 30_000 })
  const code = /Purchase code ([0-9A-F]{8})\./.exec((await done.textContent()) ?? '')?.[1]
  expect(code, 'the purchase code').toBeDefined()

  // The tickets PDF opens (fetched with the admin's token): 200 and a PDF.
  const pdf = page.waitForResponse((response) => response.url().includes('/tickets.pdf'))
  await page.getByRole('button', { name: 'Print tickets' }).click()
  const response = await pdf
  expect(response.status()).toBe(200)
  expect(response.headers()['content-type']).toContain('application/pdf')

  // Purchases finds the sale by its code, as a counter sale paid in cash.
  await page.getByRole('link', { name: 'Purchases', exact: true }).click()
  await page.getByLabel('Search by').selectOption('code')
  await page.getByLabel('Purchase code').fill(code!)
  await page.getByRole('button', { name: 'Search' }).click()
  const row = page.getByRole('list', { name: 'Purchases' }).getByRole('listitem').filter({ hasText: code! })
  await expect(row).toBeVisible()
  await expect(row).toContainText(title)
  await expect(row).toContainText('Counter · cash')
})
