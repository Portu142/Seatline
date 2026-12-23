import { expect, test, type Page } from '@playwright/test'
import {
  accounts,
  apiLogin,
  apiUrl,
  createMovie,
  demoPassword,
  madridDay,
  madridTime,
  ticketCode,
  ticketIds,
} from './support'

async function signInThroughTheForm(page: Page, email: string) {
  await page.goto('/login')
  await page.getByLabel('Email').fill(email)
  await page.getByLabel('Password').fill(demoPassword)
  await page.getByRole('button', { name: 'Sign in' }).click()
  await expect(page.getByRole('button', { name: 'Sign out' })).toBeVisible()
}

test('admin draws a hall and schedules a film in it; a customer buys a seat there and the door admits it', async ({
  page,
  request,
}) => {
  // The door lists today's screenings only: a slot ten minutes out must not cross midnight in Madrid.
  const startsAt = new Date(Date.now() + 10 * 60_000)
  test.skip(
    madridDay(new Date()) !== madridDay(startsAt),
    'Within ten minutes of midnight in Madrid the screening would fall on the next cinema day; run it a little later.',
  )
  const stamp = Date.now()
  const hall = `Studio ${stamp}`
  const title = `E2E Hall ${stamp}`
  const adminToken = await apiLogin(request, accounts.admin)
  await createMovie(request, adminToken, title)

  // Three rows of five columns, the third one an aisle, and a wheelchair space at the end of the last row.
  await signInThroughTheForm(page, accounts.admin)
  await page.goto('/admin/halls')
  await page.getByRole('link', { name: 'Add hall' }).click()
  await page.getByLabel('Name').fill(hall)
  await page.getByLabel('Rows').fill('3')
  await page.getByLabel('Columns').fill('5')
  const plan = page.getByRole('group', { name: 'Hall plan' })
  // A new plan comes with an aisle in its seventh column, gone with the size: these fifteen are all seats.
  await expect(plan.getByRole('button', { name: /, standard$/ })).toHaveCount(15)
  await plan.getByRole('button', { name: 'Column 3: make it an aisle' }).click()
  await page.getByRole('radio', { name: 'Accessible' }).check()
  await plan.getByRole('button', { name: 'Row C, seat 4, standard' }).click()
  await expect(plan.getByRole('button', { name: 'Row C, seat 4, accessible' })).toBeVisible()
  await expect(page.getByText('12 seats', { exact: true }).first()).toBeVisible()
  await page.getByRole('button', { name: 'Add hall' }).click()

  await expect(page).toHaveURL(/\/admin\/halls$/)
  const card = page.getByRole('list', { name: 'Halls of the cinema' }).getByRole('listitem').filter({ hasText: hall })
  await expect(card).toContainText('12 seats · Active')
  await expect(card).toContainText('No upcoming screenings')

  // The form offers the new hall, and the day's list names it.
  await page.getByRole('link', { name: 'Screenings', exact: true }).click()
  await page.getByRole('button', { name: 'Add screening' }).click()
  const form = page.getByRole('dialog')
  const movie = form.locator('option', { hasText: title })
  await form.getByLabel('Movie').selectOption((await movie.getAttribute('value'))!)
  await form.getByLabel('Hall').selectOption({ label: hall })
  await form.getByLabel('Date').fill(madridDay(startsAt))
  await form.getByLabel('Start time').fill(madridTime(startsAt))
  await expect(form.getByText(`${hall}. Ends at `)).toBeVisible()
  await form.getByRole('button', { name: 'Add screening' }).click()
  await expect(form).toBeHidden()
  await expect(page.getByRole('row').filter({ hasText: title })).toContainText(hall)

  // From now on the plan is locked, on the page and in the API.
  await page.getByRole('link', { name: 'Halls', exact: true }).click()
  await expect(card).toContainText('1 upcoming screening')
  await expect(card.getByRole('button', { name: `Delete ${hall}` })).toHaveCount(0)
  await card.getByRole('link', { name: `Edit ${hall}` }).click()
  await expect(page.getByText('This hall has or had screenings, so its plan cannot change.')).toBeVisible()
  await expect(page.getByLabel('Rows')).toHaveCount(0)
  await expect(plan.getByRole('button', { name: 'Row C, seat 4, accessible' })).toHaveAttribute('aria-disabled', 'true')
  await expect(page.getByRole('link', { name: `Duplicate ${hall}` })).toBeVisible()
  const hallId = page.url().split('/').at(-1)!
  const refused = await request.put(`${apiUrl}/api/admin/auditoriums/${hallId}`, {
    headers: { Authorization: `Bearer ${adminToken}` },
    data: { name: hall, plan: ['SSSSS'] },
  })
  expect(refused.status(), 'change a plan with a screening').toBe(409)
  expect(((await refused.json()) as { reason: string }).reason).toBe('has_screenings')
  await page.getByRole('button', { name: 'Sign out' }).click()

  // The customer finds the hall on the billboard, and its twelve seats on the map.
  await signInThroughTheForm(page, accounts.customer)
  await page.goto('/')
  await page.getByRole('link', { name: new RegExp(`^Choose seats for ${title} at .* in ${hall}$`) }).click()
  await expect(page.getByRole('heading', { level: 1, name: title })).toBeVisible()
  const map = page.getByRole('group', { name: `Seat map of ${hall}` })
  await expect(map.getByRole('button', { name: /available/ })).toHaveCount(12)
  await map.getByRole('button', { name: 'Row C, seat 4, available, wheelchair space' }).click()
  const screeningId = new URL(page.url()).pathname.split('/').at(-1)!
  await page.getByRole('button', { name: 'Continue' }).click()
  await page.getByRole('button', { name: /^Pay / }).click()
  await expect(page).toHaveURL(/\/pay\/simulated\//)
  await page.getByRole('button', { name: /^Pay / }).click()
  await expect(page.getByRole('heading', { name: 'Purchase confirmed' })).toBeVisible()

  await page.getByRole('link', { name: 'My tickets' }).click()
  const purchase = page.getByRole('article').filter({ has: page.getByRole('heading', { name: title }) })
  await expect(purchase).toContainText(hall)
  await expect(purchase.getByText('Row C · Seat 4', { exact: true })).toBeVisible()
  const [ticket] = await ticketIds(request, await apiLogin(request, accounts.customer), screeningId)
  await page.getByRole('button', { name: 'Sign out' }).click()

  // The door names the hall next to the film and admits that very seat.
  await signInThroughTheForm(page, accounts.validator)
  await page.getByRole('banner').getByRole('link', { name: 'Door' }).click()
  const option = page.locator('option', { hasText: title })
  await expect(option).toContainText(hall)
  await page.getByLabel('Screening').selectOption((await option.getAttribute('value'))!)
  await page.getByLabel('or type the code').fill(ticketCode(ticket))
  await page.getByRole('button', { name: 'Check' }).click()
  await expect(page.getByRole('alert').getByRole('heading')).toHaveText('Valid')
  await expect(page.getByRole('alert')).toContainText('Row C · Seat 4')
})

test('the back button asks before an unsaved drawing is left, and staying keeps it', async ({ page }) => {
  await signInThroughTheForm(page, accounts.admin)
  await page.goto('/admin/halls')
  await page.getByRole('link', { name: 'Add hall' }).click()
  const plan = page.getByRole('group', { name: 'Hall plan' })
  await page.getByRole('radio', { name: 'Empty' }).check()
  await plan.getByRole('button', { name: 'Row A, seat 1, standard' }).click()
  const painted = plan.getByRole('button', { name: 'Line 1, column 1, empty' })
  await expect(painted).toBeVisible()

  const questions: string[] = []
  let leave = false
  page.on('dialog', (dialog) => {
    questions.push(dialog.message())
    void (leave ? dialog.accept() : dialog.dismiss())
  })
  // Not `goBack`, which waits for a page that never comes. The second time shows that the history was put back.
  for (let times = 1; times <= 2; times++) {
    await page.evaluate(() => window.history.back())
    await expect.poll(() => questions.length, { message: 'the question' }).toBe(times)
    await expect(page).toHaveURL(/\/admin\/halls\/new$/)
    await expect(painted).toBeVisible()
  }
  expect(questions[0]).toContain('Leave without saving?')

  leave = true
  await page.evaluate(() => window.history.back())
  await expect(page).toHaveURL(/\/admin\/halls$/)
  await expect(page.getByRole('list', { name: 'Halls of the cinema' })).toBeVisible()
})
