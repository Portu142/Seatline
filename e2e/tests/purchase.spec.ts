import { expect, test, type Page } from '@playwright/test'
import {
  accounts,
  apiLogin,
  createCoupon,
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

/** Cents rounded half away from zero, like the server (prices are positive here). */
const roundCents = (cents: number) => Math.round(cents)
const euros = (cents: number) =>
  new Intl.NumberFormat('en-US', { style: 'currency', currency: 'EUR' }).format(cents / 100)

test('customer buys a reduced seat with a coupon and the door admits one ticket once', async ({ page, request }) => {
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
  const couponCode = `E2E${Date.now().toString(36).toUpperCase()}`.slice(0, 20)
  await createCoupon(request, adminToken, couponCode)

  // The customer signs in through the form, then picks two seats on the map.
  await signInThroughTheForm(page, accounts.customer)
  await page.goto(`/screenings/${screeningId}`)
  await expect(page.getByRole('heading', { level: 1, name: title })).toBeVisible()
  const free = page.getByRole('button', { name: /available$/ })
  await free.first().click()
  await free.first().click()
  await expect(page.getByRole('button', { name: /chosen$/ })).toHaveCount(2)
  await page.getByRole('button', { name: 'Continue' }).click()

  // Held: the second seat is Reduced (25 % off) and the coupon takes 10 % off the subtotal.
  const listCents = 850 // the screening price made by support.createScreening
  const reducedCents = roundCents((listCents * 75) / 100)
  const subtotalCents = listCents + reducedCents
  const totalCents = subtotalCents - roundCents((subtotalCents * 10) / 100)
  await page.getByLabel(/^Ticket type for Row/).nth(1).selectOption({ label: 'Reduced' })
  await page.getByLabel('Discount code').fill(couponCode)
  await page.getByRole('button', { name: 'Apply' }).click()
  await expect(page.getByText(`Code ${couponCode} applied`)).toBeVisible()
  const payButton = page.getByRole('button', { name: `Pay ${euros(totalCents)}` })
  await expect(payButton).toBeVisible()
  await payButton.click()
  await expect(page).toHaveURL(/\/pay\/simulated\//)
  await page.getByRole('button', { name: /^Pay / }).click()
  await expect(page.getByRole('heading', { name: 'Purchase confirmed' })).toBeVisible()

  // Both tickets are in My tickets, each with its type.
  await page.getByRole('link', { name: 'My tickets' }).click()
  const purchase = page.getByRole('article').filter({ has: page.getByRole('heading', { name: title }) })
  await expect(purchase.getByRole('button', { name: /^Show QR for / })).toHaveCount(2)
  await expect(purchase.getByText(/^General/)).toBeVisible()
  await expect(purchase.getByText(/^Reduced/)).toBeVisible()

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

test('customer cancels a purchase and sees it refunded', async ({ page, request }) => {
  const title = `E2E Cancel ${Date.now()}`
  const adminToken = await apiLogin(request, accounts.admin)
  const movieId = await createMovie(request, adminToken, title)
  // Five hours out: well before the 2-hour cancellation deadline.
  const screeningId = await createScreening(request, adminToken, movieId, 300)

  await signInThroughTheForm(page, accounts.customer)
  await page.goto(`/screenings/${screeningId}`)
  await expect(page.getByRole('heading', { level: 1, name: title })).toBeVisible()
  await page.getByRole('button', { name: /available$/ }).first().click()
  await expect(page.getByRole('button', { name: /chosen$/ })).toHaveCount(1)
  await page.getByRole('button', { name: 'Continue' }).click()
  await page.getByRole('button', { name: /^Pay / }).click()
  await expect(page).toHaveURL(/\/pay\/simulated\//)
  await page.getByRole('button', { name: /^Pay / }).click()
  await expect(page.getByRole('heading', { name: 'Purchase confirmed' })).toBeVisible()

  // The button appears once the confirmation email is out (sent, or stored when sending is off): wait for it.
  const cancel = page.getByRole('button', { name: 'Cancel purchase' })
  await expect(cancel).toBeVisible({ timeout: 60_000 })
  await cancel.click()
  await page.getByRole('button', { name: 'Yes, cancel and refund' }).click()
  await expect(page.getByRole('heading', { name: 'Your payment was refunded' })).toBeVisible({ timeout: 30_000 })
  await expect(page.getByText('You cancelled this purchase. We refunded your money.')).toBeVisible()

  // The ticket is still listed, now cancelled.
  await page.getByRole('link', { name: 'My tickets' }).click()
  const purchase = page.getByRole('article').filter({ has: page.getByRole('heading', { name: title }) })
  await expect(purchase.getByText('Cancelled', { exact: true })).toBeVisible()
  await expect(purchase.getByRole('button', { name: /^Show QR for / })).toHaveCount(0)
})
