import { describe, expect, test } from 'vitest'
import { t } from '../i18n'
import { ApiError } from './api'
import { clientErrorMessage } from './errors'
import { COUPON_REJECTIONS, couponRejectionMessage } from './pricing'

describe('couponRejectionMessage', () => {
  test.each([
    ['unknown', t.pricing.rejection.unknown],
    ['expired', t.pricing.rejection.expired],
    ['exhausted', t.pricing.rejection.exhausted],
    ['already_used', t.pricing.rejection.already_used],
    ['inactive', t.pricing.rejection.inactive],
  ])('%s has its own translated message', (reason, message) => {
    expect(couponRejectionMessage(reason)).toBe(message)
    expect(message.length).toBeGreaterThan(0)
  })

  test('the five codes are all distinct messages', () => {
    const messages = new Set(COUPON_REJECTIONS.map((reason) => couponRejectionMessage(reason)))
    expect(messages.size).toBe(5)
  })

  test('an unexpected code falls back to the generic message', () => {
    expect(couponRejectionMessage('something_new')).toBe(t.errors.generic)
    expect(couponRejectionMessage(undefined)).toBe(t.errors.generic)
  })
})

describe('checkout problems', () => {
  test('a refused coupon shows the message of its reason', () => {
    const error = new ApiError(409, 'Coupon not accepted.', { title: 'Coupon not accepted.', reason: 'expired' })
    expect(clientErrorMessage(error)).toBe(t.pricing.rejection.expired)
  })

  test('an unavailable ticket type and a seat outside the hold are translated by title', () => {
    const type = new ApiError(409, 'x', { title: 'Ticket type not available.' })
    const seat = new ApiError(400, 'x', { title: 'Seat not in hold.' })
    expect(clientErrorMessage(type)).toBe(t.errors.ticketTypeUnavailable)
    expect(clientErrorMessage(seat)).toBe(t.errors.seatNotInHold)
  })
})
