import { locale } from '../i18n'
import type { DoorEntry, Messages } from '../i18n/en'
import { apiFetch } from './api'
import { cinemaDate } from './door'
import { hallName } from './hallNames'

/** The cinema's time zone: every time of the log is shown in it, whatever the device's. */
export const CINEMA_ZONE = 'Europe/Madrid'

export const ACTIVITY_CATEGORIES = [
  'films',
  'screenings',
  'halls',
  'tariffs',
  'coupons',
  'orders',
  'emails',
  'users',
  'door',
] as const
export type ActivityCategory = (typeof ACTIVITY_CATEGORIES)[number]

/** One logged action. `actorId` null is the system; `data` depends on `action`. */
export interface ActivityEntry {
  id: string
  at: string
  actorId: string | null
  actorName: string
  /** e.g. `screening.cancelled`; codes added later by the API are possible. */
  action: string
  subjectId: string | null
  subjectLabel: string
  data: Record<string, unknown>
}

export interface ActivityActor {
  /** Null is the system. */
  id: string | null
  name: string
}

export interface ActivityPage {
  entries: ActivityEntry[]
  /** Opaque cursor for the next page (`before`), null on the last one. */
  next: string | null
  /** Everyone who acted in the range, whatever the actor and kind filters. */
  actors: ActivityActor[]
}

/** One field of an edit; both values are null when the field is too long to log. */
export interface ActivityChange {
  field: string
  before: string | number | boolean | null
  after: string | number | boolean | null
}

export interface ActivityParams {
  /** yyyy-MM-dd cinema days, inclusive. */
  from: string
  to: string
  /** A staff user id, or `system`. */
  actor?: string
  category?: ActivityCategory
  before?: string
}

export const activityApi = {
  list: (params: ActivityParams) => {
    const query = [
      ['from', params.from],
      ['to', params.to],
      ['actor', params.actor],
      ['category', params.category],
      ['before', params.before],
    ]
      .filter((pair): pair is [string, string] => Boolean(pair[1]))
      .map(([key, value]) => `${key}=${encodeURIComponent(value)}`)
      .join('&')
    return apiFetch<ActivityPage>(`/api/admin/activity?${query}`)
  },
}

export const activityKeys = {
  all: ['admin', 'activity'] as const,
  list: (params: Omit<ActivityParams, 'before'>) =>
    ['admin', 'activity', params.from, params.to, params.actor ?? null, params.category ?? null] as const,
}

/** The last `days` cinema days, ending today. */
export function activityRange(days = 30, now: Date = new Date()): { from: string; to: string } {
  const to = cinemaDate(now)
  const [year, month, day] = to.split('-').map(Number)
  const from = new Date(Date.UTC(year, month - 1, day - (days - 1))).toISOString().slice(0, 10)
  return { from, to }
}

const rowTime = new Intl.DateTimeFormat(locale, {
  timeZone: CINEMA_ZONE,
  day: 'numeric',
  month: 'short',
  hour: '2-digit',
  minute: '2-digit',
  hourCycle: 'h23',
})

/** "19 Dec, 13:00" (or "19 dic, 13:00") for an instant, in cinema time. */
export function formatActivityTime(iso: string): string {
  return rowTime.format(new Date(iso))
}

/** The date ("20/12") and time ("20:00") of an instant in `zone`; dashes when the value is not a date. */
function dateAndTime(iso: unknown, zone: string): { date: string; time: string } {
  const instant = typeof iso === 'string' ? new Date(iso) : null
  if (!instant || Number.isNaN(instant.getTime())) return { date: '—', time: '—' }
  const parts = Object.fromEntries(
    new Intl.DateTimeFormat('en-GB', {
      timeZone: zone,
      day: '2-digit',
      month: '2-digit',
      hour: '2-digit',
      minute: '2-digit',
      hourCycle: 'h23',
    })
      .formatToParts(instant)
      .map((part) => [part.type, part.value]),
  )
  return { date: `${parts.day}/${parts.month}`, time: `${parts.hour}:${parts.minute}` }
}

const SCREENING_UPDATED = 'screening.updated'

const text = (data: Record<string, unknown>, key: string) =>
  typeof data[key] === 'string' ? (data[key] as string) : ''
const count = (data: Record<string, unknown>, key: string) =>
  typeof data[key] === 'number' ? (data[key] as number) : 0

/** The entries at the door of a `door.*` conflict, in order. */
function doorEntries(data: Record<string, unknown>, zone: string): [DoorEntry, DoorEntry | null] {
  const entry = (at: unknown, by: unknown) => ({
    at,
    ...dateAndTime(at, zone),
    // The API says "?" when the phone gave no name.
    name: typeof by === 'string' && by !== '' && by !== '?' ? by : null,
  })
  const scanned = entry(data.scannedAt, data.scannedBy)
  if (typeof data.usedAt !== 'string') return [scanned, null]
  const used = entry(data.usedAt, data.usedBy)
  return Date.parse(data.usedAt) < Date.parse(String(data.scannedAt)) ? [used, scanned] : [scanned, used]
}

/** "Alien, 25/12 22:30": where the person was let in, if it was not at the ticket's own screening. */
function otherScreening(data: Record<string, unknown>, zone: string): string | null {
  const other = data.scannedScreening
  if (typeof other !== 'object' || other === null) return null
  const { movieTitle, startsAt } = other as Record<string, unknown>
  const { date, time } = dateAndTime(startsAt, zone)
  return [movieTitle, date === '—' ? null : `${date} ${time}`].filter(Boolean).join(', ')
}

/** The changes of an `*.updated` entry; empty for any other or a malformed one. */
export function entryChanges(entry: ActivityEntry): ActivityChange[] {
  const changes = entry.data?.changes
  return Array.isArray(changes) ? (changes as ActivityChange[]) : []
}

/**
 * The entry as one sentence in the interface language, times in `zone`. A code this build does not know gets a
 * neutral sentence (who, code, label) so a newer API never breaks the page.
 */
export function describeEntry(
  entry: ActivityEntry,
  t: Messages,
  zone: string = CINEMA_ZONE,
  loc: string = locale,
): string {
  const who = entry.actorId === null ? t.activity.system : entry.actorName
  const data = entry.data ?? {}
  const label = entry.action.startsWith('hall.') ? hallName(entry.subjectLabel, t) : entry.subjectLabel
  const sentence = t.activity.sentences[entry.action]
  if (!sentence) return t.activity.fallback(who, entry.action, label)
  const money = new Intl.NumberFormat(loc, { style: 'currency', currency: 'EUR' })
  const roleName = (key: string) => {
    const code = text(data, key)
    return Object.hasOwn(t.roles, code) ? t.roles[code as keyof Messages['roles']] : code
  }
  return sentence({
    who,
    label,
    ...dateAndTime(data.startsAt, zone),
    notified: count(data, 'notified'),
    auditorium: hallName(text(data, 'auditorium'), t),
    orders: count(data, 'orders'),
    seats: count(data, 'seats'),
    amount: money.format(count(data, 'amount')),
    whole: data.whole === true,
    method: text(data, 'method'),
    // `to` is an address in the email entries and a role code in a role change.
    to: entry.action === 'user.role_changed' ? roleName('to') : text(data, 'to'),
    role: roleName('role'),
    from: roleName('from'),
    capacity: count(data, 'capacity'),
    fromCapacity: count(data, 'fromCapacity'),
    planChanged: data.planChanged === true,
    fromName: hallName(text(data, 'fromName'), t),
    row: text(data, 'row'),
    number: count(data, 'number'),
    count: count(data, 'count'),
    entries: doorEntries(data, zone),
    otherScreening: otherScreening(data, zone),
  })
}

function describeValue(value: ActivityChange['before'], t: Messages): string {
  if (value === null || value === undefined) return t.activity.none
  if (typeof value === 'boolean') return value ? t.activity.yes : t.activity.no
  return String(value)
}
/** A screening edit's value: the start as cinema-local date and time, the price in euros, the film as logged. */
function describeScreeningValue(
  field: string,
  value: ActivityChange['before'],
  t: Messages,
  zone: string,
  loc: string,
): string {
  if (field === 'startsAt') {
    const { date, time } = dateAndTime(value, zone)
    return `${date} ${time}`
  }
  if (field === 'price' && typeof value === 'number') {
    return new Intl.NumberFormat(loc, { style: 'currency', currency: 'EUR' }).format(value)
  }
  return describeValue(value, t)
}
/** Coupon kinds arrive as the enum name; any other value is shown as logged. */
function couponKind(value: ActivityChange['before'], t: Messages): ActivityChange['before'] {
  if (value === 'Percent') return t.coupons.kindPercent
  if (value === 'Amount') return t.coupons.kindAmount
  return value
}

/** One edited field: "Title: Dune → Dune: Part Two", or "Changed the synopsis" when the values are not logged. */
export function describeChange(
  change: ActivityChange,
  t: Messages,
  action?: string,
  zone: string = CINEMA_ZONE,
  loc: string = locale,
): string {
  if (action === SCREENING_UPDATED && Object.hasOwn(t.activity.screeningFields, change.field)) {
    const name = t.activity.screeningFields[change.field]
    return `${name}: ${describeScreeningValue(change.field, change.before, t, zone, loc)} → ${describeScreeningValue(change.field, change.after, t, zone, loc)}`
  }
  const name = t.activity.fields[change.field] ?? change.field
  if (change.before === null && change.after === null) {
    return t.activity.redacted[change.field] ?? t.activity.changedField(name)
  }
  const [before, after] =
    change.field === 'kind'
      ? [couponKind(change.before, t), couponKind(change.after, t)]
      : [change.before, change.after]
  return `${name}: ${describeValue(before, t)} → ${describeValue(after, t)}`
}

/** Whether the order code of this entry's subject can be searched in the Orders tab. */
export function hasOrderCode(entry: ActivityEntry): boolean {
  return /^(order|counter|email)\./.test(entry.action) && entry.subjectLabel !== ''
}
