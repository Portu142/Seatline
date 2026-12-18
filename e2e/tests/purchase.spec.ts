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
  // The account page also links to the door (a button-styled link); the header nav link is the one under test.
  await page.getByRole('banner').getByRole('link', { name: 'Door' }).click()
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

test('customer cancels one of two seats and keeps the other', async ({ page, request }) => {
  const title = `E2E Partial ${Date.now()}`
  const adminToken = await apiLogin(request, accounts.admin)
  const movieId = await createMovie(request, adminToken, title)
  // Seven hours out: before the 2-hour cancellation deadline and clear of the other specs' screenings in the one hall.
  const screeningId = await createScreening(request, adminToken, movieId, 420)

  await signInThroughTheForm(page, accounts.customer)
  await page.goto(`/screenings/${screeningId}`)
  await expect(page.getByRole('heading', { level: 1, name: title })).toBeVisible()
  const free = page.getByRole('button', { name: /available$/ })
  await free.first().click()
  await free.first().click()
  await expect(page.getByRole('button', { name: /chosen$/ })).toHaveCount(2)
  await page.getByRole('button', { name: 'Continue' }).click()
  await page.getByRole('button', { name: /^Pay / }).click()
  await expect(page).toHaveURL(/\/pay\/simulated\//)
  await page.getByRole('button', { name: /^Pay / }).click()
  await expect(page.getByRole('heading', { name: 'Purchase confirmed' })).toBeVisible()

  // The button appears once the confirmation email is out (sent, or stored when sending is off): wait for it.
  const cancel = page.getByRole('button', { name: 'Cancel purchase' })
  await expect(cancel).toBeVisible({ timeout: 60_000 })
  await cancel.click()

  // Untick the second seat: only the first is cancelled and refunded.
  const dialog = page.getByRole('dialog')
  const seats = dialog.getByRole('checkbox')
  await expect(seats).toHaveCount(2)
  await expect(seats.nth(0)).toBeChecked()
  await expect(seats.nth(1)).toBeChecked()
  const labelOf = (index: number) => seats.nth(index).evaluate((box) => box.closest('label')?.textContent ?? '')
  const cancelledSeat = (await labelOf(0)).split(' · ')[0]
  const keptSeat = (await labelOf(1)).split(' · ')[0]
  await seats.nth(1).uncheck()
  await dialog.getByRole('button', { name: 'Yes, cancel and refund' }).click()

  // The order stays confirmed, with one refund row for the cancelled seat.
  await expect(page.getByRole('heading', { name: 'Purchase confirmed' })).toBeVisible()
  const refunds = page.getByRole('region', { name: 'Refunds' })
  await expect(refunds).toBeVisible({ timeout: 30_000 })
  const rows = refunds.getByRole('listitem')
  await expect(rows).toHaveCount(1)
  await expect(rows.first()).toContainText(cancelledSeat)
  await expect(rows.first()).toContainText('Refunded', { timeout: 30_000 })

  // The ticket list: one seat cancelled, the other still valid.
  await expect(page.getByText('Cancelled', { exact: true })).toHaveCount(1)
  await expect(page.getByText('Valid', { exact: true })).toHaveCount(1)

  // Cancel again: only the kept seat is left, ticked; this one closes the order.
  await page.getByRole('button', { name: 'Cancel purchase' }).click()
  await expect(seats).toHaveCount(1)
  await expect(seats.first()).toBeChecked()
  await expect(dialog).toContainText(keptSeat)
  await dialog.getByRole('button', { name: 'Yes, cancel and refund' }).click()
  await expect(page.getByRole('heading', { name: 'Your payment was refunded' })).toBeVisible({ timeout: 30_000 })
})
