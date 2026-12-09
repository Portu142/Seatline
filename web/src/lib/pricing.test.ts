import { describe, expect, test } from 'vitest'
import { t } from '../i18n'
import { ApiError } from './api'
import { checkoutFailure, clientErrorMessage } from './errors'
import {
  COUPON_REJECTIONS,
  checkoutSelection,
  couponAccepted,
  couponRejectionMessage,
  priceReady,
  totalToShow,
  type Quote,
} from './pricing'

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

const quote = (over: Partial<Quote> = {}): Quote => ({
  lines: [],
  subtotal: 20,
  discount: 2,
  total: 18,
  couponCode: 'ESTRENO10',
  couponRejection: null,
  ...over,
})
const seats = [{ seatId: 's1', ticketTypeId: 'general' }]

describe('couponAccepted', () => {
  test('only when the quote answered this exact code without rejecting it', () => {
    expect(couponAccepted(quote(), 'ESTRENO10')).toBe(true)
    expect(couponAccepted(quote({ couponRejection: 'expired' }), 'ESTRENO10')).toBe(false)
    expect(couponAccepted(quote({ couponCode: 'OLD' }), 'ESTRENO10')).toBe(false)
    expect(couponAccepted(quote(), null)).toBe(false)
    expect(couponAccepted(undefined, 'ESTRENO10')).toBe(false)
  })
})

describe('checkoutSelection', () => {
  test('sends the coupon only when the last quote accepted it', () => {
    expect(checkoutSelection(seats, quote(), 'ESTRENO10')).toEqual({ seats, couponCode: 'ESTRENO10' })
    expect(checkoutSelection(seats, quote({ couponRejection: 'unknown' }), 'ESTRENO10').couponCode).toBeNull()
    expect(checkoutSelection(seats, undefined, 'ESTRENO10').couponCode).toBeNull()
    expect(checkoutSelection(seats, quote({ couponCode: 'OLD' }), 'ESTRENO10').couponCode).toBeNull()
    expect(checkoutSelection(seats, quote(), null).couponCode).toBeNull()
  })

  test('sends no seats when the types are not known yet', () => {
    expect(checkoutSelection([], undefined, null)).toEqual({ seats: undefined, couponCode: null })
  })
})

describe('priceReady', () => {
  test('without a quote the plain total is what checkout charges', () => {
    expect(priceReady(false, { data: undefined, isFetching: false, isError: false })).toBe(true)
  })

  test('waits for the first answer, for a change being priced, and after a failure', () => {
    expect(priceReady(true, { data: undefined, isFetching: true, isError: false })).toBe(false)
    expect(priceReady(true, { data: quote(), isFetching: true, isError: false })).toBe(false)
    expect(priceReady(true, { data: undefined, isFetching: false, isError: true })).toBe(false)
    expect(priceReady(true, { data: quote(), isFetching: false, isError: true })).toBe(false)
  })

  test('is ready with the current answer', () => {
    expect(priceReady(true, { data: quote(), isFetching: false, isError: false })).toBe(true)
  })
})

describe('totalToShow', () => {
  test('is the quote total, or seats x price without a quote', () => {
    expect(totalToShow(quote(), 2, 10)).toBe(18)
    expect(totalToShow(undefined, 2, 10)).toBe(20)
  })
})

describe('checkoutFailure', () => {
  test('a refused coupon is dropped and explained', () => {
    const failure = checkoutFailure(new ApiError(409, 'x', { title: 'Coupon not accepted.', reason: 'exhausted' }))
    expect(failure).toMatchObject({ notice: t.pricing.rejection.exhausted, dropCoupon: true, refreshTypes: false })
  })

  test('an unavailable ticket type asks to reload the list', () => {
    const failure = checkoutFailure(new ApiError(409, 'x', { title: 'Ticket type not available.' }))
    expect(failure).toMatchObject({ notice: t.errors.ticketTypeUnavailable, dropCoupon: false, refreshTypes: true })
  })

  test('a seat outside the hold is translated', () => {
    expect(checkoutFailure(new ApiError(400, 'x', { title: 'Seat not in hold.' })).notice).toBe(t.errors.seatNotInHold)
  })

  test('a closed screening keeps its own message', () => {
    expect(checkoutFailure(new ApiError(409, 'x', { title: 'Screening is not on sale.' })).notice).toBe(
      t.errors.notOnSale,
    )
  })

  test('anything else is the generic payment failure', () => {
    expect(checkoutFailure(new ApiError(500, 'boom')).notice).toBe(t.screening.payFailed)
    expect(checkoutFailure(new ApiError(400, 'x', { title: 'One or more validation errors occurred.' })).notice).toBe(
      t.screening.payFailed,
    )
    expect(checkoutFailure(new TypeError('Failed to fetch')).notice).toBe(t.screening.payFailed)
  })

  test('a missing hold is flagged', () => {
    expect(checkoutFailure(new ApiError(404, 'Hold not found.', { title: 'Hold not found.' })).holdGone).toBe(true)
    expect(checkoutFailure(new ApiError(409, 'x')).holdGone).toBe(false)
  })
})
