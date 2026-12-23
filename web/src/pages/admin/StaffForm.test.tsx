// @vitest-environment jsdom
import { act } from 'react'
import { afterEach, beforeEach, expect, test, vi } from 'vitest'
import { t } from '../../i18n'
import { demoApi } from '../../lib/demo'
import { field, mountAdmin } from './adminTestKit'
import { StaffForm } from './StaffForm'

const warning = 'Public demo: do not enter real emails or passwords you use elsewhere.'

let kit: ReturnType<typeof mountAdmin>
beforeEach(() => {
  kit = mountAdmin()
})
afterEach(() => {
  kit.unmount()
  vi.restoreAllMocks()
})

async function render(publicDemo: boolean) {
  vi.spyOn(demoApi, 'status').mockResolvedValue({ publicDemo, resetEveryHours: null, nextResetAt: null })
  kit.render(<StaffForm onDone={() => {}} />)
  for (let i = 0; i < 2; i++) await act(() => new Promise<void>((resolve) => setTimeout(resolve, 0)))
}

/** The texts a control's aria-describedby points at. */
const descriptions = (label: string) =>
  (field(kit.container, label).getAttribute('aria-describedby') ?? '')
    .split(' ')
    .filter(Boolean)
    .map((id) => kit.container.querySelector(`[id="${id}"]`)?.textContent)

test('in the public demo the email and password fields carry the warning', async () => {
  await render(true)
  expect(kit.container.textContent?.split(warning)).toHaveLength(2)
  expect(descriptions(t.staffForm.email)).toEqual([warning])
  expect(descriptions(t.staffForm.password)).toEqual([t.staffForm.passwordHint, warning])
})

test('outside the public demo there is no warning', async () => {
  await render(false)
  expect(kit.container.textContent).not.toContain(warning)
  expect(descriptions(t.staffForm.email)).toEqual([])
  expect(descriptions(t.staffForm.password)).toEqual([t.staffForm.passwordHint])
})
