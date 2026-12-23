import { describe, expect, test } from 'vitest'
import { couponSchema, ticketTypeSchema } from './tariffs'

const type = { name: 'Reduced', nameEs: 'Reducida', discountPercent: 25, requiresProof: true, sortOrder: 1 }
const coupon = { code: 'ESTRENO10', kind: 'Percent', value: 10, maxUses: 500, expiresOn: '' }

describe('ticketTypeSchema', () => {
  test('accepts a valid type', () => {
    expect(ticketTypeSchema.safeParse(type).success).toBe(true)
  })

  test('names are at most 40 characters', () => {
    expect(ticketTypeSchema.safeParse({ ...type, name: 'a'.repeat(40) }).success).toBe(true)
    expect(ticketTypeSchema.safeParse({ ...type, name: 'a'.repeat(41) }).success).toBe(false)
    expect(ticketTypeSchema.safeParse({ ...type, nameEs: 'a'.repeat(41) }).success).toBe(false)
  })

  test('names are required', () => {
    expect(ticketTypeSchema.safeParse({ ...type, name: '  ' }).success).toBe(false)
    expect(ticketTypeSchema.safeParse({ ...type, nameEs: '' }).success).toBe(false)
  })

  test('the discount is a whole number from 0 to 90', () => {
    for (const ok of [0, 1, 90]) expect(ticketTypeSchema.safeParse({ ...type, discountPercent: ok }).success).toBe(true)
    for (const bad of [-1, 91, 12.5, Number.NaN])
      expect(ticketTypeSchema.safeParse({ ...type, discountPercent: bad }).success).toBe(false)
  })

  test('the display order is a whole number from 0', () => {
    expect(ticketTypeSchema.safeParse({ ...type, sortOrder: 0 }).success).toBe(true)
    expect(ticketTypeSchema.safeParse({ ...type, sortOrder: -1 }).success).toBe(false)
    expect(ticketTypeSchema.safeParse({ ...type, sortOrder: 1.5 }).success).toBe(false)
  })
})

describe('couponSchema', () => {
  test('accepts a valid coupon and normalizes the code to upper case', () => {
    expect(couponSchema.safeParse(coupon).success).toBe(true)
    const parsed = couponSchema.parse({ ...coupon, code: ' estreno-10 ' })
    expect(parsed.code).toBe('ESTRENO-10')
  })

  test('the code is 3 to 20 letters, digits or hyphens', () => {
    expect(couponSchema.safeParse({ ...coupon, code: 'ab' }).success).toBe(false)
    expect(couponSchema.safeParse({ ...coupon, code: 'abc' }).success).toBe(true)
    expect(couponSchema.safeParse({ ...coupon, code: 'A'.repeat(20) }).success).toBe(true)
    expect(couponSchema.safeParse({ ...coupon, code: 'A'.repeat(21) }).success).toBe(false)
    expect(couponSchema.safeParse({ ...coupon, code: 'bad code' }).success).toBe(false)
    expect(couponSchema.safeParse({ ...coupon, code: 'bad_code' }).success).toBe(false)
  })

  test('a percentage is a whole number from 1 to 90', () => {
    for (const ok of [1, 10, 90]) expect(couponSchema.safeParse({ ...coupon, value: ok }).success).toBe(true)
    for (const bad of [0, 91, 10.5, Number.NaN])
      expect(couponSchema.safeParse({ ...coupon, value: bad }).success).toBe(false)
  })

  test('a fixed amount is from 0.50 to 50.00 euros with up to two decimals', () => {
    const amount = { ...coupon, kind: 'Amount' }
    for (const ok of [0.5, 5, 7.25, 50]) expect(couponSchema.safeParse({ ...amount, value: ok }).success).toBe(true)
    for (const bad of [0.49, 0, 50.01, 1.005, Number.NaN])
      expect(couponSchema.safeParse({ ...amount, value: bad }).success).toBe(false)
  })

  test('max uses is a whole number from 1 to 100 000', () => {
    for (const ok of [1, 100_000]) expect(couponSchema.safeParse({ ...coupon, maxUses: ok }).success).toBe(true)
    for (const bad of [0, 100_001, 2.5, Number.NaN])
      expect(couponSchema.safeParse({ ...coupon, maxUses: bad }).success).toBe(false)
  })

  test('the expiry is empty or a calendar date', () => {
    expect(couponSchema.safeParse({ ...coupon, expiresOn: '2027-01-31' }).success).toBe(true)
    expect(couponSchema.safeParse({ ...coupon, expiresOn: '31/01/2027' }).success).toBe(false)
  })
})
