// @vitest-environment jsdom
import { afterEach, expect, test, vi } from 'vitest'
import { ApiError, tokens } from './api'
import { adminEmailQueryKeys, adminEmailsApi, retryRefusal, shortenError } from './adminEmails'

afterEach(() => {
  vi.unstubAllGlobals()
  vi.restoreAllMocks()
  tokens.clear()
})

function stubFetch(status: number, body?: unknown) {
  const fetchMock = vi.fn().mockImplementation(
    async () =>
      new Response(body === undefined ? null : JSON.stringify(body), {
        status,
        headers: { 'Content-Type': 'application/json' },
      }),
  )
  vi.stubGlobal('fetch', fetchMock)
  return fetchMock
}

test('list asks for the first page, then for the cursor of the previous one', async () => {
  const fetchMock = stubFetch(200, { emails: [], next: null, failedNotices: 0 })
  await adminEmailsApi.list()
  await adminEmailsApi.list('abc/def=')
  expect(fetchMock.mock.calls[0][0]).toMatch(/\/api\/admin\/emails$/)
  expect(fetchMock.mock.calls[1][0]).toMatch(/\/api\/admin\/emails\?before=abc%2Fdef%3D$/)
})

test('count, view and retry use the admin endpoints', async () => {
  const fetchMock = stubFetch(200, { failedNotices: 2 })
  expect(await adminEmailsApi.count()).toEqual({ failedNotices: 2 })
  await adminEmailsApi.view('e1')
  expect(fetchMock.mock.calls[1][0]).toMatch(/\/api\/admin\/emails\/e1$/)
  stubFetch(204)
  const retry = vi.mocked(fetch)
  await adminEmailsApi.retry('e1')
  expect(retry.mock.calls[0][0]).toMatch(/\/api\/admin\/emails\/e1\/retry$/)
  expect(retry.mock.calls[0][1]).toMatchObject({ method: 'POST' })
})

test('the query keys share one prefix so a retry refreshes list and count together', () => {
  expect(adminEmailQueryKeys.list).toEqual(expect.arrayContaining(['admin', 'emails']))
  expect(adminEmailQueryKeys.count.slice(0, 2)).toEqual(adminEmailQueryKeys.all)
  expect(adminEmailQueryKeys.list.slice(0, 2)).toEqual(adminEmailQueryKeys.all)
  expect(adminEmailQueryKeys.view('e1')).toEqual(['admin', 'emails', 'view', 'e1'])
})

test('retryRefusal reads the reason of a 409 and nothing else', () => {
  expect(retryRefusal(new ApiError(409, 'x', { reason: 'email_disabled' }))).toBe('email_disabled')
  expect(retryRefusal(new ApiError(409, 'x', { reason: 'email_not_failed' }))).toBe('email_not_failed')
  expect(retryRefusal(new ApiError(409, 'x'))).toBeNull()
  expect(retryRefusal(new ApiError(500, 'x', { reason: 'email_disabled' }))).toBeNull()
  expect(retryRefusal(new Error('x'))).toBeNull()
})

test('shortenError keeps short text and cuts long text at a word with an ellipsis', () => {
  expect(shortenError('Mailbox full')).toEqual({ text: 'Mailbox full', shortened: false })
  const long =
    'SMTP error 550: the recipient mailbox is unavailable because the account was closed by its owner last week'
  const result = shortenError(long, 40)
  expect(result.shortened).toBe(true)
  expect(result.text.endsWith('…')).toBe(true)
  expect(result.text.length).toBeLessThanOrEqual(41)
  expect(long.startsWith(result.text.slice(0, -1).trimEnd())).toBe(true)
})
