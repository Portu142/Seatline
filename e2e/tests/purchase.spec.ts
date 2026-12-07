import { expect, test, type Page } from '@playwright/test'
import {
  accounts,
  apiLogin,
  createMovie,
  createScreening,
  demoPassword,
  madridDay,
  ticketCode,
  ticketIds,
} from './support'

async function signInThroughTheForm(page: Page, email: string) {
  await page.goto('/login')
  await page.getByLabel('Email').fill(email)
  await page.getByLabel('Password').fill(demoPassword)
  await page.getByRole('button', { name: 'Sign in' }).click()
  await expect(page.getByRole('link', { name: 'My tickets' })).toBeVisible()
}

test('customer buys two seats and the door admits one ticket once', async ({ page, request }) => {
  // The door lists today's screenings only: a slot ten minutes out must not cross midnight in Madrid.
  const now = Date.now()
  test.skip(
    madridDay(new Date(now)) !== madridDay(new Date(now + 10 * 60_000)),
    'Within ten minutes of midnight in Madrid the screening would fall on the next cinema day; run it a little later.',
  )

  const title = `E2E Night Run ${Date.now()}`
  const adminToken = await apiLogin(request, accounts.admin)
  const movieId = await createMovie(request, adminToken, title)
  // Ten minutes out: on sale, and already inside the door's scanning window.
  const screeningId = await createScreening(request, adminToken, movieId, 10)

  // The customer signs in through the form, then picks two seats on the map.
  await signInThroughTheForm(page, accounts.customer)
  await page.goto(`/screenings/${screeningId}`)
  await expect(page.getByRole('heading', { level: 1, name: title })).toBeVisible()
  const free = page.getByRole('button', { name: /available$/ })
  await free.first().click()
  await free.first().click()
  await expect(page.getByRole('button', { name: /chosen$/ })).toHaveCount(2)
  await page.getByRole('button', { name: 'Continue' }).click()

  // Held: pay on the simulated page.
  await page.getByRole('button', { name: /^Pay / }).click()
  await expect(page).toHaveURL(/\/pay\/simulated\//)
  await page.getByRole('button', { name: /^Pay / }).click()
  await expect(page.getByRole('heading', { name: 'Purchase confirmed' })).toBeVisible()

  // Both tickets are in My tickets.
  await page.getByRole('link', { name: 'My tickets' }).click()
  const purchase = page.getByRole('article').filter({ has: page.getByRole('heading', { name: title }) })
  await expect(purchase.getByRole('button', { name: /^Show QR for / })).toHaveCount(2)

  // The door admits the first ticket once.
  const customerToken = await apiLogin(request, accounts.customer)
  const [firstTicket] = await ticketIds(request, customerToken, screeningId)
  const code = ticketCode(firstTicket)

  await page.getByRole('button', { name: 'Sign out' }).click()
  await signInThroughTheForm(page, accounts.validator)
  await page.getByRole('link', { name: 'Door' }).click()
  await expect(page.getByRole('heading', { level: 1, name: 'Door' })).toBeVisible()
  const option = page.locator('option', { hasText: title })
  await page.getByLabel('Screening').selectOption((await option.getAttribute('value'))!)

  const verdict = page.getByRole('alert').getByRole('heading')
  await page.getByLabel('or type the code').fill(code)
  await page.getByRole('button', { name: 'Check' }).click()
  await expect(verdict).toHaveText('Valid')
  await page.keyboard.press('Escape')
  await expect(page.getByRole('alert')).toHaveCount(0)

  await page.getByLabel('or type the code').fill(code)
  await page.getByRole('button', { name: 'Check' }).click()
  await expect(verdict).toHaveText('Already used')
})
