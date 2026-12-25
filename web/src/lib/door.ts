import { t } from '../i18n'
import { apiFetch } from './api'
import { formatCinemaTime, formatDay, formatTime, localDate } from './dates'
import { hallName } from './hallNames'
import type { DoorTicketList, LocalVerdict, OfflineScan, OfflineScanResult } from './offlineDoor/types'

export type VerdictResult = 'Valid' | 'AlreadyUsed' | 'NotValid'
export type NotValidReason = 'forged' | 'unknown' | 'cancelled' | 'other_screening' | 'not_open_yet'

/** The door's answer for one code (always 200; a missing screening is a 404 instead). */
export interface TicketVerdict {
  result: VerdictResult
  reason: NotValidReason | null
  ticket: { id: string; row: string; number: number } | null
  usedAt: string | null
  /** Display name of the staff member who let the ticket in. */
  usedBy: string | null
  otherScreening: { movieTitle: string; startsAt: string; hallName: string } | null
  /** When the door starts admitting the screening; only with reason `not_open_yet`. */
  opensAt?: string | null
  /** The ticket's type, only on a Valid verdict; `requiresProof` means staff check the proof at the door. */
  ticketType?: { name: string; requiresProof: boolean } | null
}

/** A scheduled screening on the door's day list: tickets sold and how many of them are inside. */
export interface DoorScreening {
  id: string
  movieTitle: string
  startsAt: string
  endsAt: string
  /** When the door starts admitting it (a set time before the start); earlier scans are refused. */
  opensAt: string
  hallName: string
  sold: number
  inside: number
}

export const doorApi = {
  /** The day's screenings; without a date the API uses today in the cinema's time zone. */
  screenings: (date?: string, signal?: AbortSignal) =>
    apiFetch<DoorScreening[]>(`/api/door/screenings${date ? `?date=${encodeURIComponent(date)}` : ''}`, { signal }),
  /** `scanId` identifies this scan: asked again with it, because the answer was lost, the server admits it again. */
  validate: (screeningId: string, code: string, scanId: string, signal?: AbortSignal) =>
    apiFetch<TicketVerdict>('/api/door/validate', {
      method: 'POST',
      body: JSON.stringify({ screeningId, code, scanId }),
      signal,
    }),
  /**
   * What the phone needs to check a day's tickets by itself. With `null` the server says which day is today: a phone
   * whose clock is wrong would ask for another one.
   */
  tickets: (date: string | null, signal?: AbortSignal) =>
    apiFetch<DoorTicketList>(`/api/door/tickets${date ? `?date=${encodeURIComponent(date)}` : ''}`, { signal }),
  /** Sends up to 200 admissions made without the server. Match the results by id: there can be fewer than scans. */
  sendOfflineScans: (scans: OfflineScan[], signal?: AbortSignal) =>
    apiFetch<OfflineScanResult[]>('/api/door/offline-scans', {
      method: 'POST',
      body: JSON.stringify(scans),
      signal,
    }),
}

export const doorKeys = {
  /** Prefix of every day's list, for invalidation. */
  all: ['door', 'screenings'] as const,
  screenings: (date: string) => ['door', 'screenings', date] as const,
}

const cinemaDay = new Intl.DateTimeFormat('en-CA', {
  timeZone: 'Europe/Madrid',
  year: 'numeric',
  month: '2-digit',
  day: '2-digit',
})

/** The cinema's calendar day (Europe/Madrid) as yyyy-MM-dd, whatever the device's time zone. */
export function cinemaDate(now: Date): string {
  const parts = Object.fromEntries(cinemaDay.formatToParts(now).map((p) => [p.type, p.value]))
  return `${parts.year}-${parts.month}-${parts.day}`
}

/** How long before a screening starts the door switches to it: its queue forms while the previous show still runs. */
export const NEXT_SCREENING_LEAD_MS = 45 * 60_000

/**
 * The screening the door most likely wants: the next to start once it is at most 45 minutes away, else the one in
 * progress, else the next to start, else the last of the day. With a `hall`, only its screenings count, unless it has
 * none: the door of one hall must not move to the next start in another.
 */
export function defaultScreening(
  screenings: DoorScreening[],
  now: Date,
  hall: string | null = null,
): DoorScreening | null {
  const at = now.getTime()
  const inHall = screenings.filter((s) => s.hallName === hall)
  const byStart = [...(inHall.length > 0 ? inHall : screenings)].sort(
    (a, b) => Date.parse(a.startsAt) - Date.parse(b.startsAt),
  )
  const next = byStart.find((s) => Date.parse(s.startsAt) > at)
  if (next && Date.parse(next.startsAt) - at <= NEXT_SCREENING_LEAD_MS) return next
  return (
    byStart.find((s) => Date.parse(s.startsAt) <= at && at < Date.parse(s.endsAt)) ?? next ?? byStart.at(-1) ?? null
  )
}

/**
 * Says whether a camera read should be processed. Pass `busy` while a verdict is up or a request is pending: the read is
 * not processed, and only a repeat of the code last sent is remembered (so the next guest's code, held up early, goes
 * through as soon as the door is free). `retryAt()` lets the last code through once more from that time on, even if it has
 * been in view all along: a check that ended in an error has to be repeated.
 */
export interface DuplicateFilter {
  (code: string, now: number, busy?: boolean): boolean
  retryAt(time: number): void
}

/**
 * Camera libraries report the same QR many times a second while it stays in view. The same code is ignored until it has
 * gone unseen for `windowMs` (every repeated read restarts the quiet period); a different code always goes through. The
 * server stays the source of truth.
 */
export function createDuplicateFilter(windowMs = 3_000): DuplicateFilter {
  let lastCode: string | null = null
  let lastSeenAt = 0
  let retryAt: number | null = null
  const accept = (code: string, now: number, busy = false) => {
    const repeat = code === lastCode
    if (busy) {
      if (repeat) lastSeenAt = now
      return false
    }
    const duplicate = repeat && (retryAt === null ? now - lastSeenAt < windowMs : now < retryAt)
    if (!duplicate) retryAt = null
    lastCode = code
    lastSeenAt = now
    return !duplicate
  }
  return Object.assign(accept, {
    retryAt: (time: number) => {
      retryAt = time
    },
  })
}

export type VerdictTone = 'ok' | 'warn' | 'bad'

export interface VerdictView {
  tone: VerdictTone
  title: string
  detail: string
  /** "{type}: ask for proof" when the guest's ticket type needs proof at the door. */
  proof?: string
  /** It has to be read and acted on, so it stays until somebody taps it. */
  stays?: boolean
}

/** The copy and colour of a verdict on the full-screen overlay. */
export function verdictView(verdict: LocalVerdict, now: Date = new Date()): VerdictView {
  switch (verdict.result) {
    case 'Valid': {
      const view: VerdictView = {
        tone: 'ok',
        title: t.door.valid,
        detail: verdict.ticket ? t.door.seat(verdict.ticket.row, verdict.ticket.number) : '',
      }
      if (verdict.ticketType?.requiresProof) view.proof = t.door.askProof(verdict.ticketType.name)
      return view
    }
    case 'AlreadyUsed': {
      const time = verdict.usedAt ? formatTime(verdict.usedAt) : ''
      return {
        tone: 'warn',
        title: t.door.alreadyUsed,
        detail: verdict.usedBy ? t.door.usedAtBy(time, verdict.usedBy) : t.door.usedAt(time),
      }
    }
    default:
      if (verdict.reason === 'not_in_list') {
        return {
          tone: 'warn',
          title: t.door.notInList,
          detail: t.door.notInListWhy(formatCinemaTime(verdict.listAt)),
          stays: true,
        }
      }
      // A good ticket, just early: the guest waits rather than being turned away.
      if (verdict.reason === 'not_open_yet') {
        return {
          tone: 'warn',
          title: t.door.notOpenYet,
          detail: verdict.opensAt ? t.door.opensAt(formatTime(verdict.opensAt)) : '',
        }
      }
      return { tone: 'bad', title: t.door.notValid, detail: notValidDetail(verdict, now) }
  }
}

function notValidDetail(verdict: TicketVerdict, now: Date): string {
  switch (verdict.reason) {
    case 'forged':
    case 'unknown':
    case 'cancelled':
      return t.door.reasons[verdict.reason]
    case 'other_screening': {
      const other = verdict.otherScreening
      if (!other) return t.door.reasons.other
      const time = formatTime(other.startsAt)
      const day = localDate(other.startsAt)
      const hall = hallName(other.hallName)
      return day === localDate(now.toISOString())
        ? t.door.otherScreeningToday(other.movieTitle, time, hall)
        : t.door.otherScreeningOn(other.movieTitle, formatDay(day), time, hall)
    }
    default:
      return t.door.reasons.other
  }
}
