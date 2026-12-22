import { expect, test, type APIRequestContext, type Page } from '@playwright/test'
import { accounts, apiLogin, createMovie, createScreening, daysBetween, demoPassword, madridDay, mailpitMessages } from './support'

const minute = 60_000

async function signInThroughTheForm(page: Page, email: string) {
  await page.goto('/login')
  await page.getByLabel('Email').fill(email)
  await page.getByLabel('Password').fill(demoPassword)
  await page.getByRole('button', { name: 'Sign in' }).click()
  await expect(page.getByRole('button', { name: 'Sign out' })).toBeVisible()
}

/** HH:mm in the cinema's time zone, the way the Screenings tab and the form show it. */
const madridTime = (at: Date) =>
  new Intl.DateTimeFormat('en-GB', { timeZone: 'Europe/Madrid', hour: '2-digit', minute: '2-digit', hourCycle: 'h23' }).format(at)

/** Opens the Screenings tab on the cinema day of an instant. */
async function openScreeningsOn(page: Page, at: Date) {
  await page.goto('/admin/screenings')
  const dayIndex = daysBetween(madridDay(new Date()), madridDay(at))
  await page.getByRole('group', { name: 'Choose a day' }).getByRole('button').nth(dayIndex).click()
}

/** Fills the edit dialog's date, time and price and presses Save. */
async function saveEdit(page: Page, to: Date, price: string) {
  const dialog = page.getByRole('dialog', { name: 'Edit screening' })
  await dialog.getByLabel('Date').fill(madridDay(to))
  await dialog.getByLabel('Start time').fill(madridTime(to))
  await dialog.getByLabel('Price (€)').fill(price)
  await dialog.getByRole('button', { name: 'Save' }).click()
}

async function buyOneSeat(page: Page, screeningId: string, title: string) {
  await page.goto(`/screenings/${screeningId}`)
  await expect(page.getByRole('heading', { level: 1, name: title })).toBeVisible()
  await page.getByRole('button', { name: /available$/ }).first().click()
  await expect(page.getByRole('button', { name: /chosen$/ })).toHaveCount(1)
  await page.getByRole('button', { name: 'Continue' }).click()
  await page.getByRole('button', { name: /^Pay / }).click()
  await expect(page).toHaveURL(/\/pay\/simulated\//)
  await page.getByRole('button', { name: /^Pay / }).click()
  await expect(page.getByRole('heading', { name: 'Purchase confirmed' })).toBeVisible()
}

async function scheduleMovie(request: APIRequestContext, title: string, startsInMinutes: number) {
  const adminToken = await apiLogin(request, accounts.admin)
  const movieId = await createMovie(request, adminToken, title)
  return createScreening(request, adminToken, movieId, startsInMinutes)
}

test('admin edits the price and time of a screening and finds it in the activity log', async ({ page, request }) => {
  const title = `E2E Edit ${Date.now()}`
  // Eleven hours out, clear of the other specs' screenings in the one hall; the edit moves it an hour later.
  const startsInMinutes = 660
  await scheduleMovie(request, title, startsInMinutes)
  const from = new Date(Date.now() + startsInMinutes * minute)
  const to = new Date(from.getTime() + 60 * minute)

  await signInThroughTheForm(page, accounts.admin)
  await openScreeningsOn(page, from)
  await page.getByRole('button', { name: new RegExp(`^Edit ${title} at `) }).click()
  await saveEdit(page, to, '9.50')

  // Nothing was sold, so there is no confirmation and nobody to tell.
  await expect(page.getByRole('status').filter({ hasText: 'Saved.' })).toHaveText('Saved.')
  await openScreeningsOn(page, to)
  const row = page.getByRole('row').filter({ hasText: title })
  await expect(row).toContainText(madridTime(to))
  await expect(row).toContainText('€9.50')

  await page.getByRole('link', { name: 'Activity' }).click()
  await expect(page).toHaveURL(/\/admin\/activity$/)
  await expect(page.getByText(`changed the screening of ${title}`)).toBeVisible()
})

test('admin moves a screening with a buyer, who is emailed the new time', async ({ page, request }) => {
  const title = `E2E Move ${Date.now()}`
  // Fifteen hours out: well before the 2-hour cancellation window both before and after the move.
  const startsInMinutes = 900
  const screeningId = await scheduleMovie(request, title, startsInMinutes)
  const from = new Date(Date.now() + startsInMinutes * minute)
  const to = new Date(from.getTime() + 60 * minute)

  await signInThroughTheForm(page, accounts.customer)
  await buyOneSeat(page, screeningId, title)
  await page.getByRole('button', { name: 'Sign out' }).click()

  await signInThroughTheForm(page, accounts.admin)
  await openScreeningsOn(page, from)
  await page.getByRole('button', { name: new RegExp(`^Edit ${title} at `) }).click()
  // Moving a screening with buyers asks first; accept it.
  let confirmation = ''
  page.once('dialog', (dialog) => {
    confirmation = dialog.message()
    void dialog.accept()
  })
  await saveEdit(page, to, '8.50')
  await expect(page.getByRole('status').filter({ hasText: 'Saved.' })).toHaveText('Saved. 1 buyer will be told.')
  expect(confirmation).toContain('1 seat is sold to 1 buyer')

  // The sender delivers the notice to Mailpit.
  const subject = `Your screening of ${title} has a new time`
  await expect
    .poll(async () => (await mailpitMessages(request, accounts.customer, subject)).length, { timeout: 60_000 })
    .toBe(1)

  // The Emails tab lists failed or retrying emails only (it shows no film titles): once it has loaded, no time
  // change notice is among them, so this delivery did not fail. The Mailpit poll above is the proof of delivery.
  await page.getByRole('link', { name: 'Emails' }).click()
  await expect(page).toHaveURL(/\/admin\/emails$/)
  const loaded = page.getByText('No email has failed.').or(page.getByRole('list', { name: 'Failed and retrying emails' }))
  await expect(loaded).toBeVisible()
  await expect(
    page.getByRole('list', { name: 'Failed and retrying emails' }).getByText('Time change notice'),
  ).toHaveCount(0)
  await page.getByRole('link', { name: 'Activity' }).click()
  await expect(page.getByText(`changed the screening of ${title}`)).toContainText('notified 1 buyer')
})
