import { expect, test } from '@playwright/test'
import { accounts, apiLogin, apiUrl, demoPassword } from './support'

// The e2e stack has no demo catalogue, hence no history, and a screening cannot be scheduled in the past. Every
// period the tab offers ends yesterday, so each one is empty here: the test pins that path (the empty state, the
// period switch, and the CSV endpoint the tab's button calls). The charts and the button itself are covered by the
// web unit tests and the API tests, which can seed history.
test('admin lands on the overview, switches period and gets the sales CSV', async ({ page, request }) => {
  await page.goto('/login')
  await page.getByLabel('Email').fill(accounts.admin)
  await page.getByLabel('Password').fill(demoPassword)
  await page.getByRole('button', { name: 'Sign in' }).click()
  await expect(page.getByRole('button', { name: 'Sign out' })).toBeVisible()

  await page.goto('/admin')
  await expect(page).toHaveURL(/\/admin\/overview$/)
  await expect(page.getByRole('heading', { level: 2, name: 'Overview' })).toBeVisible()

  const thirty = page.getByRole('button', { name: '30 days' })
  const eightWeeks = page.getByRole('button', { name: '8 weeks' })
  await expect(thirty).toHaveAttribute('aria-pressed', 'true')
  await expect(page.getByText('No screenings in this period.')).toBeVisible()
  await expect(page.getByRole('link', { name: 'Create them in Screenings.' })).toBeVisible()
  await expect(page.getByRole('button', { name: 'Export CSV' })).toHaveCount(0)

  const overview = page.waitForResponse((response) => response.url().includes('/api/admin/overview?'))
  await eightWeeks.click()
  const { from, to } = Object.fromEntries(new URL((await overview).url()).searchParams) as Record<string, string>
  await expect(eightWeeks).toHaveAttribute('aria-pressed', 'true')
  await expect(thirty).toHaveAttribute('aria-pressed', 'false')
  expect(from, 'the period start').toMatch(/^\d{4}-\d{2}-\d{2}$/)
  await expect(page.getByText('No screenings in this period.')).toBeVisible()

  // The CSV of that very period: named by the range, a header row and nothing else.
  const token = await apiLogin(request, accounts.admin)
  const csv = await request.get(`${apiUrl}/api/admin/sales.csv?from=${from}&to=${to}`, {
    headers: { Authorization: `Bearer ${token}` },
  })
  expect(csv.status()).toBe(200)
  expect(csv.headers()['content-disposition']).toContain(`seatline-sales-${from}_${to}.csv`)
  const body = (await csv.body()).toString('utf8')
  expect(body.charCodeAt(0), 'a UTF-8 BOM').toBe(0xfeff)
  expect(body.slice(1).trimEnd()).toBe(
    'Date,Start,Film,Seats,Tickets sold,Occupancy %,Revenue,Counter tickets,Counter revenue,Hall',
  )
})
