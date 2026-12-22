import { expect, test, type APIRequestContext, type Page } from '@playwright/test'
import { accounts, apiLogin, apiUrl, createMovie, createScreening, demoPassword, madridDay } from './support'

// Meets the password rules; the account it opens lives only in the throwaway e2e database.
const staffPassword = 'E2eDoorStaff2026'

async function signInThroughTheForm(page: Page, email: string, password: string) {
  await page.goto('/login')
  await page.getByLabel('Email').fill(email)
  await page.getByLabel('Password').fill(password)
  await page.getByRole('button', { name: 'Sign in' }).click()
}

/**
 * The door page needs a screening today to offer its code field. After the other specs the one hall is taken, so one
 * is only added when the day has none.
 */
async function ensureScreeningToday(request: APIRequestContext) {
  const adminToken = await apiLogin(request, accounts.admin)
  const response = await request.get(`${apiUrl}/api/door/screenings`, {
    headers: { Authorization: `Bearer ${adminToken}` },
  })
  expect(response.ok(), 'list the door screenings').toBeTruthy()
  if (((await response.json()) as unknown[]).length > 0) return

  const now = Date.now()
  test.skip(
    madridDay(new Date(now)) !== madridDay(new Date(now + 10 * 60_000)),
    'Within ten minutes of midnight in Madrid the screening would fall on the next cinema day; run it a little later.',
  )
  const movieId = await createMovie(request, adminToken, `E2E Staff ${now}`)
  // Ten minutes out: already inside the door's opening window.
  await createScreening(request, adminToken, movieId, 10)
}

test('admin adds door staff, who loses access as soon as the account is deactivated', async ({
  page,
  browser,
  request,
}) => {
  await ensureScreeningToday(request)
  const stamp = Date.now().toString(36)
  const name = `Door Staff ${stamp}`
  const email = `door.${stamp}@e2e.test`

  await signInThroughTheForm(page, accounts.admin, demoPassword)
  await expect(page.getByRole('button', { name: 'Sign out' })).toBeVisible()
  await page.goto('/admin/users')
  await page.getByRole('button', { name: 'Add staff member' }).click()
  const dialog = page.getByRole('dialog')
  await dialog.getByLabel('Name').fill(name)
  await dialog.getByLabel('Email').fill(email)
  await dialog.getByLabel('Role').selectOption({ label: 'Door staff' })
  await dialog.getByLabel('Initial password').fill(staffPassword)
  await dialog.getByRole('button', { name: 'Add staff member' }).click()
  await expect(dialog).toBeHidden()
  await page.getByLabel('Search by name or email').fill(email)
  const row = page.getByRole('row').filter({ hasText: email })
  await expect(row.getByRole('cell', { name: 'Door staff', exact: true })).toBeVisible()

  // On their own device the new person signs in and works the door.
  const staffContext = await browser.newContext()
  const door = await staffContext.newPage()
  await signInThroughTheForm(door, email, staffPassword)
  await door.getByRole('banner').getByRole('link', { name: 'Door' }).click()
  await expect(door.getByRole('heading', { level: 1, name: 'Door' })).toBeVisible()
  const code = door.getByLabel('or type the code')
  const check = door.getByRole('button', { name: 'Check' })
  await code.fill('not-a-ticket')
  await check.click()
  await expect(door.getByRole('alert').getByRole('heading')).toHaveText('Not valid')
  await door.keyboard.press('Escape')
  await expect(door.getByRole('alert')).toHaveCount(0)

  page.once('dialog', (confirm) => void confirm.accept())
  await row.getByRole('button', { name: `Deactivate ${name}` }).click()
  await expect(row.getByRole('cell', { name: 'Deactivated', exact: true })).toBeVisible()

  // The door page is still open; the next code they check is refused and ends their session.
  await expect(door).toHaveURL(/\/door$/)
  await code.fill('not-a-ticket')
  const refused = door.waitForResponse((response) => response.url().endsWith('/api/door/validate'))
  await check.click()
  expect((await refused).status()).toBe(401)
  await expect(door).toHaveURL(/\/login$/)

  await door.getByLabel('Email').fill(email)
  await door.getByLabel('Password').fill(staffPassword)
  await door.getByRole('button', { name: 'Sign in' }).click()
  await expect(door.getByText('This account is deactivated. Ask the box office.')).toBeVisible()
  await expect(door).toHaveURL(/\/login$/)
  await staffContext.close()

  await page.getByRole('link', { name: 'Activity' }).click()
  await expect(page.getByText(`Daniel Ruiz added ${name} (Door staff)`)).toBeVisible()
  await expect(page.getByText(`Daniel Ruiz deactivated ${name}'s account`)).toBeVisible()
})
