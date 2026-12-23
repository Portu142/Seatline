import { createHmac } from 'node:crypto'
import { expect, type APIRequestContext } from '@playwright/test'

export const apiUrl = process.env.E2E_API_URL ?? 'http://localhost:8080'
export const demoPassword = process.env.E2E_DEMO_PASSWORD ?? 'Seatline2026!'

// The ticket code is `SL1.{ticketId:N}.{base64url HMAC-SHA256}`. The API only serves it as a QR image, so the
// door test signs it with the key the e2e stack runs with (docker-compose.yml default).
const ticketsKey = process.env.E2E_TICKETS_SIGNING_KEY ?? 'dev-only-ticket-signing-key-change-me-0123456789'

export const accounts = {
  customer: 'customer@seatline.dev',
  admin: 'admin@seatline.dev',
  validator: 'validator@seatline.dev',
} as const

const minute = 60_000

/** The cinema's calendar day (Europe/Madrid) of an instant, as YYYY-MM-DD. */
export function madridDay(at: Date): string {
  return new Intl.DateTimeFormat('en-CA', { timeZone: 'Europe/Madrid' }).format(at)
}

/** HH:mm in the cinema's time zone, the way the box office shows it. */
export function madridTime(at: Date): string {
  return new Intl.DateTimeFormat('en-GB', {
    timeZone: 'Europe/Madrid',
    hour: '2-digit',
    minute: '2-digit',
    hourCycle: 'h23',
  }).format(at)
}

/** Whole days from one YYYY-MM-DD to another. */
export function daysBetween(from: string, to: string): number {
  return Math.round((Date.parse(to) - Date.parse(from)) / (24 * 60 * minute))
}

/** Signs in through the API and returns the access token. */
export async function apiLogin(request: APIRequestContext, email: string): Promise<string> {
  const response = await request.post(`${apiUrl}/api/auth/login`, { data: { email, password: demoPassword } })
  expect(response.ok(), `login as ${email}`).toBeTruthy()
  return ((await response.json()) as { accessToken: string }).accessToken
}

const bearer = (token: string) => ({ Authorization: `Bearer ${token}` })

/** Adds a movie without a poster through the box office API. */
export async function createMovie(
  request: APIRequestContext,
  adminToken: string,
  title: string,
  durationMinutes = 60,
): Promise<string> {
  const response = await request.post(`${apiUrl}/api/admin/movies`, {
    headers: bearer(adminToken),
    data: { title, synopsis: 'Made by the end-to-end tests.', durationMinutes, ageRating: 'TP', posterUrl: null },
  })
  expect(response.status(), 'create movie').toBe(201)
  return ((await response.json()) as { id: string }).id
}

/** Schedules a screening in Hall 1, whatever other halls there are, `startsInMinutes` from now. */
export async function createScreening(
  request: APIRequestContext,
  adminToken: string,
  movieId: string,
  startsInMinutes: number,
): Promise<string> {
  const halls = await request.get(`${apiUrl}/api/auditoriums`)
  const hall = ((await halls.json()) as { id: string; name: string }[]).find(({ name }) => name === 'Hall 1')
  expect(hall, 'Hall 1').toBeDefined()
  const response = await request.post(`${apiUrl}/api/admin/screenings`, {
    headers: bearer(adminToken),
    data: {
      movieId,
      auditoriumId: hall!.id,
      startsAt: new Date(Date.now() + startsInMinutes * minute).toISOString(),
      price: 8.5,
    },
  })
  expect(response.status(), 'create screening').toBe(201)
  return ((await response.json()) as { id: string }).id
}

/** Creates a Percent coupon (10 %, 5 uses, no expiry) through the box office API. */
export async function createCoupon(request: APIRequestContext, adminToken: string, code: string): Promise<void> {
  const response = await request.post(`${apiUrl}/api/admin/coupons`, {
    headers: bearer(adminToken),
    data: { code, kind: 'Percent', value: 10, maxUses: 5, expiresOn: null },
  })
  expect(response.status(), 'create coupon').toBe(201)
}

/** The ids of the customer's tickets for one screening, in the order the API lists them. */
export async function ticketIds(request: APIRequestContext, customerToken: string, screeningId: string) {
  const response = await request.get(`${apiUrl}/api/tickets`, { headers: bearer(customerToken) })
  expect(response.ok(), 'list tickets').toBeTruthy()
  const tickets = (await response.json()) as { id: string; screening: { id: string } }[]
  return tickets.filter((ticket) => ticket.screening.id === screeningId).map((ticket) => ticket.id)
}

export function ticketCode(ticketId: string): string {
  const payload = `SL1.${ticketId.replaceAll('-', '')}`
  return `${payload}.${createHmac('sha256', ticketsKey).update(payload).digest('base64url')}`
}

export const mailpitUrl = process.env.E2E_MAILPIT_URL ?? 'http://localhost:8025'

/** The messages Mailpit holds for one recipient with exactly this subject. */
export async function mailpitMessages(request: APIRequestContext, to: string, subject: string) {
  const response = await request.get(`${mailpitUrl}/api/v1/search`, { params: { query: `to:${to} subject:"${subject}"` } })
  expect(response.ok(), 'search Mailpit').toBeTruthy()
  return ((await response.json()) as { messages: { ID: string; Subject: string }[] }).messages.filter(
    (message) => message.Subject === subject,
  )
}
