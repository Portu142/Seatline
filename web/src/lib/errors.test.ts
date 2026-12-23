import { afterEach, beforeEach, expect, test, vi } from 'vitest'
import { t } from '../i18n'
import { es } from '../i18n/es'
import { ApiError } from './api'
import { checkoutFailure, clientErrorMessage, humanError, isClientError } from './errors'

beforeEach(() => {
  vi.spyOn(console, 'error').mockImplementation(() => {})
})

afterEach(() => {
  vi.restoreAllMocks()
})

test('a failed fetch reads as being offline, never as the browser message', () => {
  const message = humanError(new TypeError('Failed to fetch'))
  expect(message).toBe(t.errors.offline)
  expect(message).not.toContain('Failed to fetch')
})

test('429 asks the user to slow down', () => {
  expect(humanError(new ApiError(429, 'whatever'))).toBe(t.errors.tooMany)
})

test('5xx is a server problem', () => {
  expect(humanError(new ApiError(500, 'Internal Server Error'))).toBe(t.errors.server)
  expect(humanError(new ApiError(503, 'Service Unavailable'))).toBe(t.errors.server)
})

test('a 4xx with a known API title is translated', () => {
  expect(humanError(new ApiError(404, 'Screening not found.'))).toBe(t.errors.notFound)
  expect(humanError(new ApiError(409, 'Screening is not on sale.'))).toBe(t.errors.notOnSale)
})

test('any other error is generic and hides the raw message', () => {
  expect(humanError(new ApiError(400, 'Some internal detail'))).toBe(t.errors.generic)
  expect(humanError(new Error('boom'))).toBe(t.errors.generic)
  expect(humanError('nope')).toBe(t.errors.generic)
})

test('the original error is logged', () => {
  const error = new TypeError('Failed to fetch')
  humanError(error)
  expect(console.error).toHaveBeenCalledWith(error)
})

test('only a 4xx other than 429 is a message written for the person', () => {
  expect(isClientError(new ApiError(400, 'Title is required.'))).toBe(true)
  expect(isClientError(new ApiError(409, 'Overlaps.'))).toBe(true)
  expect(isClientError(new ApiError(429, 'whatever'))).toBe(false)
  expect(isClientError(new ApiError(502, 'Bad Gateway'))).toBe(false)
  expect(isClientError(new TypeError('Failed to fetch'))).toBe(false)
})

test('clientErrorMessage never shows the API sentence', () => {
  const validation = new ApiError(400, 'StartsAt must be in the future.', {
    title: 'One or more validation errors occurred.',
    errors: { StartsAt: ['StartsAt must be in the future.'] },
  })
  const conflict = new ApiError(409, 'An account with this email already exists.', {
    title: 'Email already registered',
  })

  expect(clientErrorMessage(validation)).toBe(t.errors.invalid)
  expect(clientErrorMessage(conflict)).toBe(t.errors.generic)
})

test('clientErrorMessage translates known problems by title', () => {
  const locked = new ApiError(401, 'Too many failed attempts. Try again in a few minutes.', { title: 'Account locked' })
  const missing = new ApiError(404, 'Movie not found.', { title: 'Movie not found.' })

  expect(clientErrorMessage(locked)).toBe(t.errors.locked)
  expect(clientErrorMessage(missing)).toBe(t.errors.notFound)
})

test('a deactivated account is named, in both languages', () => {
  const deactivated = new ApiError(401, 'Account deactivated', { title: 'Account deactivated' })

  expect(clientErrorMessage(deactivated)).toBe('This account is deactivated. Ask the box office.')
  expect(humanError(deactivated)).toBe(t.errors.deactivated)
  expect(es.errors.deactivated).toBe('Esta cuenta está desactivada. Habla con la taquilla.')
})

test('a request turned away while the demo resets says so, in both languages', () => {
  const restarting = new ApiError(503, 'The public demo is being reset.', { title: 'Demo restarting' })
  const message = 'The demo is restarting. Try again in a few seconds.'

  expect(humanError(restarting)).toBe(message)
  expect(clientErrorMessage(restarting)).toBe(message)
  expect(checkoutFailure(restarting).notice).toBe(message)
  expect(es.errors.demoRestarting).toBe('La demo se está reiniciando. Inténtalo de nuevo en unos segundos.')
  expect(humanError(new ApiError(503, 'x', { title: 'Service Unavailable' }))).toBe(t.errors.server)
})
