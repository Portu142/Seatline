import { expect, test } from 'vitest'
import { refundPreview, refundedTotal } from './refunds'

const ticket = (id: string, status: 'Valid' | 'Used' | 'Cancelled', price: number) => ({ id, status, price })

test('one seat of two refunds its own price', () => {
  const order = { amount: 15.75, refunded: 0, tickets: [ticket('a', 'Valid', 7.88), ticket('b', 'Valid', 7.87)] }
  expect(refundPreview(order, new Set(['a']))).toBe(7.88)
})

test('every seat refunds exactly what was paid', () => {
  const order = { amount: 15.75, refunded: 0, tickets: [ticket('a', 'Valid', 7.88), ticket('b', 'Valid', 7.87)] }
  expect(refundPreview(order, new Set(['a', 'b']))).toBe(15.75)
})

test('the last seat gets the remainder, not its own price', () => {
  const order = { amount: 15.75, refunded: 7.89, tickets: [ticket('a', 'Cancelled', 7.88), ticket('b', 'Valid', 7.87)] }
  expect(refundPreview(order, new Set(['b']))).toBe(7.86)
})

test('a used seat is never refunded, so the other seat keeps its price', () => {
  const order = { amount: 15.75, refunded: 0, tickets: [ticket('a', 'Used', 7.88), ticket('b', 'Valid', 7.87)] }
  expect(refundPreview(order, new Set(['b']))).toBe(7.87)
})

test('nothing selected refunds nothing', () => {
  const order = { amount: 15.75, refunded: 0, tickets: [ticket('a', 'Valid', 7.88), ticket('b', 'Valid', 7.87)] }
  expect(refundPreview(order, new Set())).toBe(0)
})

test('refundedTotal adds in cents', () => {
  expect(refundedTotal([{ amount: 1.1 }, { amount: 2.2 }])).toBe(3.3)
  expect(refundedTotal(undefined)).toBe(0)
})
