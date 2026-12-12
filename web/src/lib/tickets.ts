import { apiFetch, apiFetchBlob, apiFetchText } from './api'

export type TicketStatus = 'Valid' | 'Used' | 'Cancelled'

/** What the customer sees: a valid ticket whose screening is over was never used. */
export type TicketDisplayStatus = TicketStatus | 'NotUsed'

export interface TicketScreening {
  id: string
  movieTitle: string
  startsAt: string
  endsAt: string
  hallName: string
}

export interface Ticket {
  id: string
  orderId: string
  /** When the order was paid; tells apart several orders for one screening. */
  orderPaidAt: string
  status: TicketStatus
  row: string
  number: number
  /** Name in the request language and the price paid; absent from an older API. */
  ticketTypeName?: string
  price?: number
  screening: TicketScreening
}

export interface TicketGroup {
  screening: TicketScreening
  tickets: Ticket[]
}

export type EmailStatus = 'Pending' | 'Sent' | 'Failed' | 'NotSent' | 'Withdrawn'

export interface OrderEmail {
  to: string
  subject: string
  html: string
  status: EmailStatus
  sentAt: string | null
  attachmentName: string
}

export const ticketsApi = {
  list: () => apiFetch<Ticket[]>('/api/tickets'),
  qrSvg: (id: string) => apiFetchText(`/api/tickets/${id}/qr.svg`),
  orderPdf: (orderId: string) => apiFetchBlob(`/api/orders/${orderId}/tickets.pdf`),
  orderEmail: (orderId: string) => apiFetch<OrderEmail>(`/api/orders/${orderId}/email`),
}

/** Row then number, with row "AA" after "Z". */
export const seatOrder = (a: Ticket, b: Ticket) =>
  a.row.length - b.row.length || a.row.localeCompare(b.row) || a.number - b.number

/**
 * Groups tickets by screening. A screening is upcoming until it ends; upcoming groups run soonest first,
 * past ones most recent first, and the seats inside a group by row then number.
 */
export function groupByScreening(tickets: Ticket[], now: number): { upcoming: TicketGroup[]; past: TicketGroup[] } {
  const groups = new Map<string, TicketGroup>()
  for (const ticket of tickets) {
    const group = groups.get(ticket.screening.id)
    if (group) group.tickets.push(ticket)
    else groups.set(ticket.screening.id, { screening: ticket.screening, tickets: [ticket] })
  }

  const all = [...groups.values()]
  for (const group of all) group.tickets.sort(seatOrder)

  const startsAt = (group: TicketGroup) => Date.parse(group.screening.startsAt)
  const isUpcoming = (group: TicketGroup) => Date.parse(group.screening.endsAt) > now
  return {
    upcoming: all.filter(isUpcoming).sort((a, b) => startsAt(a) - startsAt(b)),
    past: all.filter((group) => !isUpcoming(group)).sort((a, b) => startsAt(b) - startsAt(a)),
  }
}

/** `NotUsed` for a Valid ticket once its screening has ended; every other status is shown as stored. */
export function displayStatus(ticket: Ticket, now: Date): TicketDisplayStatus {
  return ticket.status === 'Valid' && now.getTime() >= Date.parse(ticket.screening.endsAt) ? 'NotUsed' : ticket.status
}

/** How many past screenings the list shows before "Show older". */
export const PAST_GROUPS_SHOWN = 3

/** The most recent past groups, or all of them once expanded. */
export const pastGroupsShown = <T>(past: T[], expanded: boolean): T[] =>
  expanded ? past : past.slice(0, PAST_GROUPS_SHOWN)

/** Saves a blob through a temporary link, then releases the object URL. */
export function downloadBlob(blob: Blob, fileName: string) {
  const url = URL.createObjectURL(blob)
  const link = document.createElement('a')
  link.href = url
  link.download = fileName
  document.body.appendChild(link)
  link.click()
  link.remove()
  window.setTimeout(() => URL.revokeObjectURL(url), 1000)
}

/** `seatline-tickets-{last 8 hex digits of the order id, lower case}.pdf`, matching the API's attachment name. */
export function ticketsPdfName(orderId: string): string {
  return `seatline-tickets-${orderId.replaceAll('-', '').slice(-8).toLowerCase()}.pdf`
}

/** Sent, NotSent or Withdrawn: the confirmation email can no longer cancel the order (only a Failed email refunds it). */
export const emailSettled = (status: EmailStatus | undefined) =>
  status === 'Sent' || status === 'NotSent' || status === 'Withdrawn'

/** While the email body isn't stored yet, the viewer asks again this often, for at most this long. */
export const EMAIL_PREPARING_POLL_MS = 3000
export const EMAIL_PREPARING_LIMIT_MS = 120_000

/** How often a paid order whose email isn't settled is reloaded, so an email_undeliverable refund shows up. */
export const EMAIL_WATCH_MS = 60_000

/** The next poll for a not-yet-stored email body, or false once the viewer has waited long enough. */
export const preparingPollInterval = (startedAt: number, now: number): number | false =>
  now - startedAt < EMAIL_PREPARING_LIMIT_MS ? EMAIL_PREPARING_POLL_MS : false
