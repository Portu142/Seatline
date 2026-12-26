import { expect, test } from 'vitest'
import { z } from './zod'

test('forms are checked without writing code on the fly, which the content policy refuses', () => {
  expect(z.config().jitless).toBe(true)
})
