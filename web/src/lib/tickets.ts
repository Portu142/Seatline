import { apiFetch, apiFetchBlob, apiFetchText } from './api'

export type TicketStatus = 'Valid' | 'Used' | 'Cancelled'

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
  status: TicketStatus
  row: string
  number: number
  screening: TicketScreening
}

export interface TicketGroup {
  screening: TicketScreening
  tickets: Ticket[]
}

export type EmailStatus = 'Pending' | 'Sent' | 'Failed' | 'NotSent'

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

/** `seatline-tickets-{first 8 of the order id}.pdf`, matching the API's attachment name. */
export function ticketsPdfName(orderId: string): string {
  return `seatline-tickets-${orderId.replaceAll('-', '').slice(0, 8)}.pdf`
}
