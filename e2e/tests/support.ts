import { createHash, createHmac } from 'node:crypto'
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

/** Adds a hall through the box office API, for a spec that needs one of its own. Returns its id. */
export async function createHall(request: APIRequestContext, adminToken: string, name: string, plan: string[]) {
  const response = await request.post(`${apiUrl}/api/admin/auditoriums`, {
    headers: bearer(adminToken),
    data: { name, plan },
  })
  expect(response.status(), 'create hall').toBe(201)
  return ((await response.json()) as { id: string }).id
}

/** Schedules a screening `startsInMinutes` from now, in Hall 1 unless another hall is given. */
export async function createScreening(
  request: APIRequestContext,
  adminToken: string,
  movieId: string,
  startsInMinutes: number,
  hallId?: string,
): Promise<string> {
  const halls = await request.get(`${apiUrl}/api/auditoriums`)
  const hall = ((await halls.json()) as { id: string; name: string }[]).find(({ id, name }) =>
    hallId ? id === hallId : name === 'Hall 1',
  )
  expect(hall, hallId ? 'the hall' : 'Hall 1').toBeDefined()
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

/** Registers a customer through the API and returns their access token. */
export async function createCustomer(request: APIRequestContext, email: string, password: string, name: string) {
  const response = await request.post(`${apiUrl}/api/auth/register`, { data: { email, password, displayName: name } })
  expect(response.status(), 'register').toBe(201)
  return ((await response.json()) as { accessToken: string }).accessToken
}

/** Adds a member of the door staff through the box office API. */
export async function createDoorStaff(
  request: APIRequestContext,
  adminToken: string,
  email: string,
  password: string,
  name: string,
): Promise<void> {
  const response = await request.post(`${apiUrl}/api/admin/users`, {
    headers: bearer(adminToken),
    data: { email, password, displayName: name, role: 'validator' },
  })
  expect(response.status(), 'create door staff').toBe(201)
}

/** Buys the first free seats of a screening (8 at most) through the API, on the simulated gateway. */
export async function buySeats(
  request: APIRequestContext,
  customerToken: string,
  screeningId: string,
  seats: number,
): Promise<void> {
  const headers = bearer(customerToken)
  const map = await request.get(`${apiUrl}/api/screenings/${screeningId}/seats`)
  const free = ((await map.json()) as { seats: { id: string; state: string }[] }).seats.filter(
    ({ state }) => state === 'available',
  )
  const hold = await request.post(`${apiUrl}/api/screenings/${screeningId}/holds`, {
    headers,
    data: { seatIds: free.slice(0, seats).map(({ id }) => id) },
  })
  expect(hold.status(), 'hold').toBe(201)
  const { holdId } = (await hold.json()) as { holdId: string }
  const checkout = await request.post(`${apiUrl}/api/holds/${holdId}/checkout`, { headers, data: { language: 'en' } })
  expect(checkout.status(), 'checkout').toBe(200)
  const { orderId } = (await checkout.json()) as { orderId: string }
  const paid = await request.post(`${apiUrl}/api/payments/simulated/${orderId}/pay`, { headers })
  expect(paid.status(), 'pay').toBe(200)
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

/** What the server has of a ticket, from the door's list of today: whether it was used, when, by whom and by which scan. */
export async function ticketAtTheDoor(request: APIRequestContext, staffToken: string, code: string) {
  const response = await request.get(`${apiUrl}/api/door/tickets`, { headers: bearer(staffToken) })
  expect(response.ok(), 'the list of the door').toBeTruthy()
  const { tickets } = (await response.json()) as { tickets: DoorListTicket[] }
  const hash = createHash('sha256').update(code).digest('hex')
  const ticket = tickets.find(({ codeHash }) => codeHash === hash)
  expect(ticket, 'the ticket on the list of the door').toBeDefined()
  return ticket!
}

interface DoorListTicket {
  codeHash: string
  row: string
  number: number
  status: 'Valid' | 'Used' | 'Cancelled'
  usedAt: string | null
  usedBy: string | null
  usedScanId: string | null
}

/** The lines of the kind Door that Activity has today for a film. */
export async function doorActivity(request: APIRequestContext, adminToken: string, title: string) {
  const today = madridDay(new Date())
  const response = await request.get(`${apiUrl}/api/admin/activity`, {
    headers: bearer(adminToken),
    params: { from: today, to: today, category: 'door' },
  })
  expect(response.ok(), 'the activity log').toBeTruthy()
  const { entries } = (await response.json()) as { entries: { action: string; subjectLabel: string }[] }
  return entries.filter(({ subjectLabel }) => subjectLabel === title).map(({ action }) => action)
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
