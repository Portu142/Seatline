// @vitest-environment jsdom
import { afterEach, beforeEach, describe, expect, test, vi } from 'vitest'
import { t } from '../../i18n'
import { ApiError } from '../../lib/api'
import { couponQueryKeys, couponsApi, type AdminCoupon } from '../../lib/tariffs'
import { button, click, field, mountAdmin, setValue } from './adminTestKit'
import { CouponForm } from './CouponForm'
import { CouponsPage } from './CouponsPage'

const fresh: AdminCoupon = {
  id: 'c1',
  code: 'ESTRENO10',
  kind: 'Percent',
  value: 10,
  maxUses: 500,
  uses: 0,
  expiresOn: null,
  active: true,
}
const used: AdminCoupon = {
  ...fresh,
  id: 'c2',
  code: 'FIVER',
  kind: 'Amount',
  value: 5,
  maxUses: 20,
  uses: 3,
  expiresOn: '2027-01-31',
}
const off: AdminCoupon = { ...fresh, id: 'c3', code: 'OLD', active: false }

let kit: ReturnType<typeof mountAdmin>
beforeEach(() => {
  kit = mountAdmin()
  vi.spyOn(console, 'error').mockImplementation(() => {})
})
afterEach(() => {
  kit.unmount()
  vi.restoreAllMocks()
})

describe('CouponsPage', () => {
  function renderPage(coupons: AdminCoupon[]) {
    kit.client.setQueryData(couponQueryKeys.list, coupons)
    kit.render(<CouponsPage />)
  }

  test('a row shows the code, the kind, the value and used / max', () => {
    renderPage([fresh, used])
    const text = kit.container.textContent ?? ''
    expect(text).toContain('ESTRENO10')
    expect(text).toContain(t.coupons.uses(0, 500))
    expect(text).toContain(t.coupons.uses(3, 20))
    expect(text).toContain(t.coupons.kindPercent)
    expect(text).toContain(t.coupons.kindAmount)
    expect(t.coupons.uses(3, 20)).toBe('3 / 20')
  })

  test('an inactive coupon offers to activate it; an active one to deactivate it', () => {
    renderPage([fresh, off])
    expect(button(kit.container, 'Activate OLD')).toBeTruthy()
    expect(button(kit.container, 'Deactivate ESTRENO10')).toBeTruthy()
  })

  test('activating calls the API', async () => {
    renderPage([off])
    const call = vi.spyOn(couponsApi, 'activate').mockResolvedValue({ ...off, active: true })
    await click(button(kit.container, 'Activate OLD'))
    expect(call).toHaveBeenCalledWith('c3')
  })
})

describe('CouponForm', () => {
  test('an unused coupon can change every field', () => {
    kit.render(<CouponForm coupon={fresh} onDone={() => {}} />)
    expect((field(kit.container, t.couponForm.code) as HTMLInputElement).readOnly).toBe(false)
    expect((field(kit.container, t.couponForm.kind) as HTMLSelectElement).disabled).toBe(false)
    expect((field(kit.container, t.couponForm.value) as HTMLInputElement).readOnly).toBe(false)
    expect(kit.container.textContent).not.toContain(t.couponForm.lockedHint)
  })

  test('a used coupon keeps its code, kind and value, but max uses and expiry stay editable', () => {
    kit.render(<CouponForm coupon={used} onDone={() => {}} />)
    expect((field(kit.container, t.couponForm.code) as HTMLInputElement).readOnly).toBe(true)
    expect((field(kit.container, t.couponForm.kind) as HTMLSelectElement).disabled).toBe(true)
    expect((field(kit.container, t.couponForm.value) as HTMLInputElement).readOnly).toBe(true)
    expect((field(kit.container, t.couponForm.maxUses) as HTMLInputElement).readOnly).toBe(false)
    expect((field(kit.container, t.couponForm.expiresOn) as HTMLInputElement).readOnly).toBe(false)
    expect(kit.container.textContent).toContain(t.couponForm.lockedHint)
  })

  test('saving a used coupon sends its fixed terms with the new limits', async () => {
    const update = vi.spyOn(couponsApi, 'update').mockResolvedValue(used)
    kit.render(<CouponForm coupon={used} onDone={() => {}} />)
    setValue(field(kit.container, t.couponForm.maxUses), '40')
    await click(button(kit.container, t.couponForm.saveChanges))
    expect(update).toHaveBeenCalledWith('c2', {
      code: 'FIVER',
      kind: 'Amount',
      value: 5,
      maxUses: 40,
      expiresOn: '2027-01-31',
    })
  })

  test('the code goes up as upper case; a blank expiry is no expiry', async () => {
    const create = vi.spyOn(couponsApi, 'create').mockResolvedValue(fresh)
    kit.render(<CouponForm onDone={() => {}} />)
    setValue(field(kit.container, t.couponForm.code), 'estreno10')
    setValue(field(kit.container, t.couponForm.value), '10')
    setValue(field(kit.container, t.couponForm.maxUses), '500')
    await click(button(kit.container, t.coupons.add))
    expect(create).toHaveBeenCalledWith({
      code: 'ESTRENO10',
      kind: 'Percent',
      value: 10,
      maxUses: 500,
      expiresOn: null,
    })
  })

  test('the value rules follow the kind', async () => {
    const create = vi.spyOn(couponsApi, 'create').mockResolvedValue(fresh)
    kit.render(<CouponForm onDone={() => {}} />)
    setValue(field(kit.container, t.couponForm.code), 'SAVE')
    setValue(field(kit.container, t.couponForm.maxUses), '5')
    setValue(field(kit.container, t.couponForm.value), '7.5')
    await click(button(kit.container, t.coupons.add))
    expect(create).not.toHaveBeenCalled()
    expect(kit.container.textContent).toContain(t.couponForm.errors.percentRange)

    setValue(field(kit.container, t.couponForm.kind), 'Amount')
    await click(button(kit.container, t.coupons.add))
    expect(create).toHaveBeenCalledWith({ code: 'SAVE', kind: 'Amount', value: 7.5, maxUses: 5, expiresOn: null })
  })

  test('a malformed code is refused before anything is sent', async () => {
    const create = vi.spyOn(couponsApi, 'create')
    kit.render(<CouponForm onDone={() => {}} />)
    setValue(field(kit.container, t.couponForm.code), 'bad code')
    setValue(field(kit.container, t.couponForm.value), '10')
    setValue(field(kit.container, t.couponForm.maxUses), '5')
    await click(button(kit.container, t.coupons.add))
    expect(create).not.toHaveBeenCalled()
    expect(kit.container.textContent).toContain(t.couponForm.errors.codeFormat)
  })

  test.each([
    ['Coupon code already exists.', t.errors.couponCodeExists],
    ['Coupon terms are locked.', t.errors.couponTermsLocked],
    ['Coupon not found.', t.errors.couponNotFound],
  ])('a 409/404 titled "%s" shows its translation', async (title, message) => {
    vi.spyOn(couponsApi, 'update').mockRejectedValue(
      new ApiError(title === 'Coupon not found.' ? 404 : 409, title, { title }),
    )
    kit.render(<CouponForm coupon={fresh} onDone={() => {}} />)
    await click(button(kit.container, t.couponForm.saveChanges))
    expect(kit.container.querySelector('[role="alert"]')?.textContent).toBe(message)
  })
})
