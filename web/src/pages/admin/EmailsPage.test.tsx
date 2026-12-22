// @vitest-environment jsdom
import { act } from 'react'
import { MemoryRouter } from 'react-router'
import { afterEach, beforeEach, describe, expect, test, vi } from 'vitest'
import { t } from '../../i18n'
import { ApiError } from '../../lib/api'
import { adminEmailsApi, type AdminEmail, type AdminEmailPage } from '../../lib/adminEmails'
import { button, click, mountAdmin } from './adminTestKit'
import { EmailsPage } from './EmailsPage'

const mail = (id: string, patch: Partial<AdminEmail> = {}): AdminEmail => ({
  id,
  createdAt: '2026-12-19T12:00:00Z',
  to: 'ana@seatline.dev',
  kind: 'cancellation',
  state: 'failed',
  attempts: 3,
  maxAttempts: 6,
  nextAttemptAt: null,
  lastError: 'Mailbox full',
  orderId: `o-${id}`,
  orderCode: 'A1B2C3D4',
  outcome: 'notTold',
  ...patch,
})

const failedNotice = mail('e1')
const refundedConfirmation = mail('e2', {
  kind: 'confirmation',
  to: 'bea@seatline.dev',
  orderCode: 'B2C3D4E5',
  outcome: 'refunded',
})
const keptConfirmation = mail('e3', {
  kind: 'confirmation',
  to: 'cris@seatline.dev',
  orderCode: 'C3D4E5F6',
  outcome: 'kept',
})
const retrying = mail('e4', {
  state: 'retrying',
  attempts: 1,
  to: 'dani@seatline.dev',
  orderCode: 'D4E5F6A7',
  outcome: 'retrying',
  nextAttemptAt: '2026-12-19T12:30:00Z',
  lastError: null,
})

const page = (emails: AdminEmail[], next: string | null = null): AdminEmailPage => ({
  emails,
  next,
  failedNotices: emails.filter((e) => e.kind === 'cancellation' && e.state === 'failed').length,
})

let kit: ReturnType<typeof mountAdmin>
beforeEach(() => {
  // jsdom has no modal dialogs: open/close just toggle the attribute.
  HTMLDialogElement.prototype.showModal = function () {
    this.setAttribute('open', '')
  }
  HTMLDialogElement.prototype.close = function () {
    this.removeAttribute('open')
  }
  kit = mountAdmin()
  vi.spyOn(console, 'error').mockImplementation(() => {})
})
afterEach(() => {
  kit.unmount()
  vi.restoreAllMocks()
})

async function open() {
  await act(async () => {
    kit.render(
      <MemoryRouter>
        <EmailsPage />
      </MemoryRouter>,
    )
  })
  await vi.waitFor(() => expect(kit.container.querySelector('[data-skeleton]')).toBeNull())
}

const rows = () => [...kit.container.querySelectorAll('li[data-email]')] as HTMLElement[]
const rowFor = (to: string) => rows().find((row) => row.textContent?.includes(to))!
const inRow = (row: HTMLElement, name: string) => button(row, name)

describe('EmailsPage', () => {
  test('a row shows recipient, kind, order code link, attempts and the shortened last error', async () => {
    const long = `SMTP 550 ${'the recipient mailbox is unavailable '.repeat(5)}`.trim()
    vi.spyOn(adminEmailsApi, 'list').mockResolvedValue(page([mail('e1', { lastError: long })]))
    await open()
    const row = rows()[0]
    expect(kit.container.querySelector('h2')!.textContent).toBe(t.emails.title)
    expect(row.textContent).toContain('ana@seatline.dev')
    expect(row.textContent).toContain(t.emails.kinds.cancellation)
    expect(row.textContent).toContain(t.emails.attempts(3, 6))
    expect(t.emails.attempts(3, 6)).toBe('3 of 6')
    const link = row.querySelector('a')!
    expect(link.textContent).toBe('A1B2C3D4')
    expect(link.getAttribute('href')).toBe('/admin/orders?code=A1B2C3D4')
    // 12:00 UTC on 19 December is 13:00 in Madrid.
    expect(row.querySelector('time')!.textContent).toContain('13:00')
    // The long error is cut; the full text comes on demand.
    expect(row.textContent).not.toContain(long)
    await click(inRow(row, t.emails.showError))
    expect(row.textContent).toContain(long)
    await click(inRow(row, t.emails.hideError))
    expect(row.textContent).not.toContain(long)
  })

  test('a short error needs no toggle', async () => {
    vi.spyOn(adminEmailsApi, 'list').mockResolvedValue(page([failedNotice]))
    await open()
    expect(rows()[0].textContent).toContain('Mailbox full')
    expect(() => button(rows()[0], t.emails.showError)).toThrow()
  })

  test('each outcome has its own sentence, and a retry names its next attempt', async () => {
    vi.spyOn(adminEmailsApi, 'list').mockResolvedValue(
      page([failedNotice, refundedConfirmation, keptConfirmation, retrying]),
    )
    await open()
    expect(rowFor('ana@').textContent).toContain(t.emails.outcomes.notTold)
    expect(rowFor('bea@').textContent).toContain(t.emails.outcomes.refunded)
    expect(rowFor('cris@').textContent).toContain(t.emails.outcomes.kept)
    // 12:30 UTC is 13:30 in Madrid.
    expect(rowFor('dani@').textContent).toContain(t.emails.outcomes.retrying('19 Dec, 13:30'))
    expect(rowFor('dani@').textContent).toContain(t.emails.states.retrying)
    expect(rowFor('ana@').textContent).toContain(t.emails.states.failed)
  })

  test('a retrying row without a next attempt time still says it is retrying', async () => {
    vi.spyOn(adminEmailsApi, 'list').mockResolvedValue(page([{ ...retrying, nextAttemptAt: null }]))
    await open()
    expect(rows()[0].textContent).toContain(t.emails.outcomes.retrying(null))
  })

  test('Retry is offered only on failed cancellation notices', async () => {
    vi.spyOn(adminEmailsApi, 'list').mockResolvedValue(
      page([failedNotice, refundedConfirmation, keptConfirmation, retrying]),
    )
    await open()
    expect(inRow(rowFor('ana@'), t.emails.retry)).toBeTruthy()
    for (const who of ['bea@', 'cris@', 'dani@']) {
      expect(() => inRow(rowFor(who), t.emails.retry)).toThrow()
    }
  })

  test('a failed time change notice names its kind and outcome and can be retried', async () => {
    const notice = mail('e9', { kind: 'rescheduled', outcome: 'notToldTime', to: 'eva@seatline.dev' })
    vi.spyOn(adminEmailsApi, 'list').mockResolvedValue(page([notice]))
    const retry = vi.spyOn(adminEmailsApi, 'retry').mockResolvedValue(undefined)
    await open()

    const text = rows()[0].textContent ?? ''
    expect(text).toContain('Time change notice')
    expect(text).toContain('The customer has not been told the new time.')
    await click(inRow(rows()[0], t.emails.retry))
    expect(retry).toHaveBeenCalledWith('e9')
    expect(kit.container.querySelector('[role="status"]')!.textContent).toBe(
      'The time change notice of order A1B2C3D4 will be sent again.',
    )
    expect(t.emails.retryQueued('A1B2C3D4', 'cancellation')).toBe(
      'The cancellation notice of order A1B2C3D4 will be sent again.',
    )
  })

  test('a retrying time change notice has no Retry button', async () => {
    const notice = mail('e8', { kind: 'rescheduled', state: 'retrying', outcome: 'retrying', lastError: null })
    vi.spyOn(adminEmailsApi, 'list').mockResolvedValue(page([notice]))
    await open()
    expect(() => inRow(rows()[0], t.emails.retry)).toThrow()
  })

  test('a successful retry refetches the list and the count', async () => {
    const list = vi
      .spyOn(adminEmailsApi, 'list')
      .mockResolvedValueOnce(page([failedNotice]))
      .mockResolvedValue(page([{ ...failedNotice, state: 'retrying', outcome: 'retrying', attempts: 0 }]))
    const retry = vi.spyOn(adminEmailsApi, 'retry').mockResolvedValue(undefined)
    kit.client.setQueryData(['admin', 'emails', 'count'], { failedNotices: 1 })
    await open()

    await click(inRow(rows()[0], t.emails.retry))
    expect(retry).toHaveBeenCalledWith('e1')
    await vi.waitFor(() => expect(list).toHaveBeenCalledTimes(2))
    expect(kit.client.getQueryState(['admin', 'emails', 'count'])!.isInvalidated).toBe(true)
    await vi.waitFor(() => expect(rows()[0].textContent).toContain(t.emails.states.retrying))
    expect(() => inRow(rows()[0], t.emails.retry)).toThrow()
    expect(kit.container.querySelector('[role="status"]')!.textContent).toContain(
      t.emails.retryQueued('A1B2C3D4', 'cancellation'),
    )
  })

  test('a 409 email_disabled says this installation does not send email', async () => {
    vi.spyOn(adminEmailsApi, 'list').mockResolvedValue(page([failedNotice]))
    vi.spyOn(adminEmailsApi, 'retry').mockRejectedValue(new ApiError(409, 'x', { reason: 'email_disabled' }))
    await open()
    await click(inRow(rows()[0], t.emails.retry))
    expect(kit.container.querySelector('[role="alert"]')!.textContent).toBe(t.emails.disabled)
    expect(inRow(rows()[0], t.emails.retry).disabled).toBe(false)
  })

  test('a 409 email_superseded says a newer time change notice replaced it', async () => {
    vi.spyOn(adminEmailsApi, 'list').mockResolvedValue(page([failedNotice]))
    vi.spyOn(adminEmailsApi, 'retry').mockRejectedValue(new ApiError(409, 'x', { reason: 'email_superseded' }))
    await open()
    await click(inRow(rows()[0], t.emails.retry))
    expect(kit.container.querySelector('[role="alert"]')!.textContent).toBe(t.emails.superseded)
  })

  test('any other 409 says it was already retried and refreshes the list', async () => {
    const list = vi.spyOn(adminEmailsApi, 'list').mockResolvedValue(page([failedNotice]))
    vi.spyOn(adminEmailsApi, 'retry').mockRejectedValue(new ApiError(409, 'x', { reason: 'email_not_failed' }))
    await open()
    await click(inRow(rows()[0], t.emails.retry))
    expect(kit.container.querySelector('[role="alert"]')!.textContent).toBe(t.emails.alreadyRetried)
    await vi.waitFor(() => expect(list.mock.calls.length).toBeGreaterThan(1))
  })

  test('another failure shows the generic message and the button works again', async () => {
    vi.spyOn(adminEmailsApi, 'list').mockResolvedValue(page([failedNotice]))
    vi.spyOn(adminEmailsApi, 'retry').mockRejectedValue(new ApiError(500, 'Boom'))
    await open()
    await click(inRow(rows()[0], t.emails.retry))
    expect(kit.container.querySelector('[role="alert"]')!.textContent).toBe(t.errors.server)
    expect(inRow(rows()[0], t.emails.retry).disabled).toBe(false)
  })

  test('View email opens the viewer fed by the admin endpoint', async () => {
    vi.spyOn(adminEmailsApi, 'list').mockResolvedValue(page([refundedConfirmation]))
    const view = vi.spyOn(adminEmailsApi, 'view').mockResolvedValue({
      to: 'bea@seatline.dev',
      subject: 'Your tickets for Dune',
      html: '<p>Hello</p>',
      status: 'Failed',
      sentAt: null,
      attachmentName: 'tickets.pdf',
    })
    await open()
    await click(inRow(rows()[0], t.emails.view))
    await vi.waitFor(() => expect(document.body.textContent).toContain('Your tickets for Dune'))
    expect(view).toHaveBeenCalledWith('e2')
    expect(document.body.textContent).toContain(t.emails.viewerTitle)
    expect(document.body.textContent).toContain(t.emailViewer.failed)
  })

  test('shows the skeleton while loading', async () => {
    vi.spyOn(adminEmailsApi, 'list').mockReturnValue(new Promise(() => {}))
    await act(async () => {
      kit.render(
        <MemoryRouter>
          <EmailsPage />
        </MemoryRouter>,
      )
    })
    expect(kit.container.querySelector('[data-skeleton]')).not.toBeNull()
  })

  test('an empty list says nothing failed', async () => {
    vi.spyOn(adminEmailsApi, 'list').mockResolvedValue(page([]))
    await open()
    expect(kit.container.textContent).toContain(t.emails.empty)
    expect(kit.container.textContent).toContain(t.emails.emptyHint)
    expect(t.emails.empty).toBe('No email has failed.')
    expect(rows()).toHaveLength(0)
  })

  test('a failed load offers to retry', async () => {
    const list = vi
      .spyOn(adminEmailsApi, 'list')
      .mockRejectedValueOnce(new ApiError(500, 'Boom'))
      .mockResolvedValue(page([failedNotice]))
    await open()
    expect(kit.container.textContent).toContain(t.emails.loadError)
    await click(button(kit.container, t.errors.retry))
    await vi.waitFor(() => expect(rows()).toHaveLength(1))
    expect(list).toHaveBeenCalledTimes(2)
  })

  test('Load more fetches the next page with the cursor and appends it', async () => {
    const list = vi
      .spyOn(adminEmailsApi, 'list')
      .mockResolvedValueOnce(page([failedNotice], 'cursor-1'))
      .mockResolvedValueOnce(page([refundedConfirmation]))
    await open()
    expect(rows()).toHaveLength(1)
    await click(button(kit.container, t.emails.loadMore))
    await vi.waitFor(() => expect(rows()).toHaveLength(2))
    expect(list.mock.calls[1][0]).toBe('cursor-1')
    expect(() => button(kit.container, t.emails.loadMore)).toThrow()
  })
})

describe('EmailsPage viewer on a 404', () => {
  test('an email that was never rendered says so, without polling or the customer texts', async () => {
    vi.spyOn(adminEmailsApi, 'list').mockResolvedValue(page([failedNotice]))
    const view = vi.spyOn(adminEmailsApi, 'view').mockRejectedValue(new ApiError(404, 'Email not found.'))
    await open()
    await click(inRow(rows()[0], t.emails.view))
    await vi.waitFor(() => expect(document.body.textContent).toContain(t.emails.neverRendered))
    expect(document.body.textContent).not.toContain(t.emailViewer.preparing)
    expect(document.body.textContent).not.toContain(t.emailViewer.notAvailableYet)
    await new Promise((resolve) => setTimeout(resolve, 1500))
    expect(view).toHaveBeenCalledTimes(1)
  })
})
