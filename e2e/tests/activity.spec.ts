import { expect, test } from '@playwright/test'
import { accounts, demoPassword } from './support'

// An admin action shows up in the log under the admin's name, and a stack with no failed email shows the empty
// Emails tab. The e2e stack has no demo content, so nothing else is on either tab.
test('admin creates a coupon and finds it in the activity log; the emails tab is empty', async ({ page }) => {
  const code = `ACT${Date.now().toString(36).toUpperCase()}`.slice(0, 20)

  await page.goto('/login')
  await page.getByLabel('Email').fill(accounts.admin)
  await page.getByLabel('Password').fill(demoPassword)
  await page.getByRole('button', { name: 'Sign in' }).click()
  await expect(page.getByRole('button', { name: 'Sign out' })).toBeVisible()

  await page.goto('/admin/coupons')
  await page.getByRole('button', { name: 'Add coupon' }).click()
  const dialog = page.getByRole('dialog')
  await dialog.getByLabel('Code').fill(code)
  await dialog.getByLabel('Value').fill('10')
  await dialog.getByLabel('Maximum uses').fill('5')
  await dialog.getByRole('button', { name: 'Add coupon' }).click()
  await expect(page.getByRole('cell', { name: code, exact: true })).toBeVisible()

  await page.getByRole('link', { name: 'Activity' }).click()
  await expect(page).toHaveURL(/\/admin\/activity$/)
  await expect(page.getByText(`created the coupon ${code}`)).toBeVisible()

  await page.getByRole('link', { name: 'Emails' }).click()
  await expect(page).toHaveURL(/\/admin\/emails$/)
  await expect(page.getByText('No email has failed.')).toBeVisible()
})
