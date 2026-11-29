import { expect, test } from 'vitest'
import { detectLanguage } from './index'

test('detectLanguage picks the first supported language', () => {
  expect(detectLanguage(['fr', 'es-ES'])).toBe('es')
  expect(detectLanguage(['de'])).toBe('en')
  expect(detectLanguage([])).toBe('en')
})
