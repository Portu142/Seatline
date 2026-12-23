// @vitest-environment jsdom
import { afterEach, beforeEach, describe, expect, test, vi } from 'vitest'
import { t } from '../../i18n'
import { ApiError } from '../../lib/api'
import { tariffQueryKeys, tariffsApi, type AdminTicketType } from '../../lib/tariffs'
import { button, click, field, mountAdmin, setValue } from './adminTestKit'
import { TariffForm } from './TariffForm'
import { TariffsPage } from './TariffsPage'

const general: AdminTicketType = {
  id: 't1',
  name: 'General',
  nameEs: 'General',
  discountPercent: 0,
  requiresProof: false,
  isDefault: true,
  active: true,
  sortOrder: 0,
}
const reduced: AdminTicketType = {
  id: 't2',
  name: 'Reduced',
  nameEs: 'Reducida',
  discountPercent: 25,
  requiresProof: true,
  isDefault: false,
  active: true,
  sortOrder: 1,
}
const retired: AdminTicketType = {
  ...reduced,
  id: 't3',
  name: 'Student',
  nameEs: 'Estudiante',
  active: false,
  sortOrder: 2,
}

let kit: ReturnType<typeof mountAdmin>
beforeEach(() => {
  kit = mountAdmin()
  vi.spyOn(console, 'error').mockImplementation(() => {})
})
afterEach(() => {
  kit.unmount()
  vi.restoreAllMocks()
})

describe('TariffsPage', () => {
  function renderPage(types: AdminTicketType[]) {
    kit.client.setQueryData(tariffQueryKeys.list, types)
    kit.render(<TariffsPage />)
  }

  test('the default type cannot be deactivated; the others can', () => {
    renderPage([general, reduced])
    // The page renders a list for mobile and a table for desktop: both carry the controls.
    const deactivate = [...kit.container.querySelectorAll('button')].filter((b) =>
      b.getAttribute('aria-label')?.startsWith('Deactivate'),
    )
    const byLabel = (name: string) => deactivate.filter((b) => b.getAttribute('aria-label') === `Deactivate ${name}`)
    expect(byLabel('General').length).toBeGreaterThan(0)
    expect(byLabel('General').every((b) => b.disabled)).toBe(true)
    expect(byLabel('Reduced').every((b) => !b.disabled)).toBe(true)
  })

  test('an inactive type offers to activate it', () => {
    renderPage([general, retired])
    expect(button(kit.container, 'Activate Student')).toBeTruthy()
  })

  test('deactivating asks first, then calls the API', async () => {
    renderPage([general, reduced])
    const call = vi.spyOn(tariffsApi, 'deactivate').mockResolvedValue({ ...reduced, active: false })
    const confirm = vi.spyOn(window, 'confirm').mockReturnValueOnce(false).mockReturnValueOnce(true)

    await click(button(kit.container, 'Deactivate Reduced'))
    expect(call).not.toHaveBeenCalled()
    await click(button(kit.container, 'Deactivate Reduced'))
    expect(confirm).toHaveBeenCalledTimes(2)
    expect(call).toHaveBeenCalledWith('t2')
  })
})

describe('TariffForm', () => {
  test('the default type has its discount fixed at 0 and says why', () => {
    kit.render(<TariffForm ticketType={general} onDone={() => {}} />)
    const discount = field(kit.container, t.tariffForm.discount) as HTMLInputElement
    expect(discount.readOnly).toBe(true)
    expect(discount.value).toBe('0')
    expect(kit.container.textContent).toContain(t.tariffForm.defaultHint)
  })

  test('any other type has an editable discount', () => {
    kit.render(<TariffForm ticketType={reduced} onDone={() => {}} />)
    expect((field(kit.container, t.tariffForm.discount) as HTMLInputElement).readOnly).toBe(false)
    expect(kit.container.textContent).not.toContain(t.tariffForm.defaultHint)
  })

  test('creating sends the filled-in type', async () => {
    const create = vi.spyOn(tariffsApi, 'create').mockResolvedValue(reduced)
    const done = vi.fn()
    kit.render(<TariffForm onDone={done} />)
    setValue(field(kit.container, t.tariffForm.name), 'Senior')
    setValue(field(kit.container, t.tariffForm.nameEs), 'Mayores')
    setValue(field(kit.container, t.tariffForm.discount), '30')
    setValue(field(kit.container, t.tariffForm.sortOrder), '3')
    ;(field(kit.container, t.tariffForm.requiresProof) as HTMLInputElement).click()
    await click(button(kit.container, t.tariffs.add))

    expect(create).toHaveBeenCalledWith({
      name: 'Senior',
      nameEs: 'Mayores',
      discountPercent: 30,
      requiresProof: true,
      sortOrder: 3,
    })
    expect(done).toHaveBeenCalled()
  })

  test('a discount over 90 is refused before anything is sent', async () => {
    const create = vi.spyOn(tariffsApi, 'create')
    kit.render(<TariffForm onDone={() => {}} />)
    setValue(field(kit.container, t.tariffForm.name), 'Free')
    setValue(field(kit.container, t.tariffForm.nameEs), 'Gratis')
    setValue(field(kit.container, t.tariffForm.discount), '95')
    setValue(field(kit.container, t.tariffForm.sortOrder), '1')
    await click(button(kit.container, t.tariffs.add))
    expect(create).not.toHaveBeenCalled()
    expect(kit.container.textContent).toContain(t.tariffForm.errors.discountRange)
  })

  test('a 409 about the default type shows the translated message, not the server sentence', async () => {
    vi.spyOn(tariffsApi, 'update').mockRejectedValue(
      new ApiError(409, 'Default ticket type is fixed.', { title: 'Default ticket type is fixed.' }),
    )
    kit.render(<TariffForm ticketType={general} onDone={() => {}} />)
    await click(button(kit.container, t.tariffForm.saveChanges))
    expect(kit.container.querySelector('[role="alert"]')?.textContent).toBe(t.errors.defaultTypeFixed)
  })
})
