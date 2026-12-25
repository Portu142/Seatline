import { describe, expect, test } from 'vitest'
import { t } from '../i18n'
import { formatDay, formatTime, localDate } from './dates'
import {
  cinemaDate,
  createDuplicateFilter,
  defaultScreening,
  verdictView,
  type DoorScreening,
  type TicketVerdict,
} from './door'
import { tokenFactory } from './useOccupancyUpdates'

function screening(id: string, startsAt: string, endsAt: string, hallName = 'Hall 1'): DoorScreening {
  const opensAt = new Date(Date.parse(startsAt) - 45 * 60_000).toISOString()
  return { id, movieTitle: `Movie ${id}`, startsAt, endsAt, opensAt, hallName, sold: 0, inside: 0 }
}

const early = screening('early', '2026-12-04T16:00:00Z', '2026-12-04T18:00:00Z')
const middle = screening('middle', '2026-12-04T19:00:00Z', '2026-12-04T21:00:00Z')
const late = screening('late', '2026-12-04T21:30:00Z', '2026-12-04T23:30:00Z')

describe('defaultScreening', () => {
  test('defaultScreening prefers the one in progress, then the next', () => {
    const list = [late, early, middle]
    // In progress wins while the next one is more than 45 minutes away.
    expect(defaultScreening(list, new Date('2026-12-04T17:00:00Z'))?.id).toBe('early')
    expect(defaultScreening(list, new Date('2026-12-04T20:40:00Z'))?.id).toBe('middle')
    // Between screenings: the next one to start.
    expect(defaultScreening(list, new Date('2026-12-04T18:30:00Z'))?.id).toBe('middle')
    // Before the first: the first.
    expect(defaultScreening(list, new Date('2026-12-04T10:00:00Z'))?.id).toBe('early')
    // After the last one ended: the last.
    expect(defaultScreening(list, new Date('2026-12-04T23:59:00Z'))?.id).toBe('late')
    expect(defaultScreening([], new Date())).toBeNull()
  })

  test('the next screening takes over 45 minutes before it starts, while the current one still runs', () => {
    const list = [late, early, middle]
    // late starts at 21:30; middle runs until 21:00.
    expect(defaultScreening(list, new Date('2026-12-04T20:44:00Z'))?.id).toBe('middle')
    expect(defaultScreening(list, new Date('2026-12-04T20:45:00Z'))?.id).toBe('late')
    expect(defaultScreening(list, new Date('2026-12-04T20:50:00Z'))?.id).toBe('late')
    // Nothing in progress and the next one 40 minutes away: the next one.
    expect(defaultScreening(list, new Date('2026-12-04T18:20:00Z'))?.id).toBe('middle')
  })

  test('at a hall, only its screenings count while it has any', () => {
    const other = screening('other', '2026-12-04T17:00:00Z', '2026-12-04T19:00:00Z', 'Hall 2')
    const list = [late, other, early, middle]
    const soon = new Date('2026-12-04T16:15:00Z')
    expect(defaultScreening(list, soon)?.id).toBe('other')
    expect(defaultScreening(list, soon, 'Hall 1')?.id).toBe('early')
    expect(defaultScreening(list, new Date('2026-12-04T10:00:00Z'), 'Hall 2')?.id).toBe('other')
    expect(defaultScreening(list, new Date('2026-12-04T20:50:00Z'), 'Hall 2')?.id).toBe('other')
    expect(defaultScreening(list, soon, 'Hall 9')?.id).toBe('other')
  })
})

describe('cinemaDate', () => {
  test('the door day rolls over at midnight in Madrid, not on the device clock', () => {
    // Winter: UTC+1.
    expect(cinemaDate(new Date('2026-12-04T22:59:00Z'))).toBe('2026-12-04')
    expect(cinemaDate(new Date('2026-12-04T23:00:00Z'))).toBe('2026-12-05')
    // Summer: UTC+2.
    expect(cinemaDate(new Date('2026-07-01T21:59:00Z'))).toBe('2026-07-01')
    expect(cinemaDate(new Date('2026-07-01T22:00:00Z'))).toBe('2026-07-02')
  })
})

describe('createDuplicateFilter', () => {
  test('duplicate filter ignores the same code within 3 s and accepts it later', () => {
    const accept = createDuplicateFilter()
    expect(accept('A', 0)).toBe(true)
    expect(accept('A', 1_000)).toBe(false)
    // Still in view: every read restarts the quiet period.
    expect(accept('A', 3_500)).toBe(false)
    // A different code goes through at once.
    expect(accept('B', 3_600)).toBe(true)
    expect(accept('A', 3_700)).toBe(true)
    // Out of view for 3 s, then read again: processed.
    expect(accept('A', 6_700)).toBe(true)
  })

  test('the window is configurable', () => {
    const accept = createDuplicateFilter(500)
    expect(accept('A', 0)).toBe(true)
    expect(accept('A', 400)).toBe(false)
    expect(accept('A', 950)).toBe(true)
  })

  test('a new code read while the door is busy is not recorded, so it goes through once the door is free', () => {
    const accept = createDuplicateFilter()
    expect(accept('A', 0)).toBe(true)
    // The next guest holds up B while A's verdict is still on screen.
    expect(accept('B', 500, true)).toBe(false)
    expect(accept('B', 1_000, true)).toBe(false)
    // Verdict gone, B still in view: sent at once.
    expect(accept('B', 2_600)).toBe(true)
  })

  test('reads of the code just sent keep it quiet while busy', () => {
    const accept = createDuplicateFilter()
    expect(accept('A', 0)).toBe(true)
    expect(accept('A', 2_500, true)).toBe(false)
    // The read at 2.5 s restarted the quiet period.
    expect(accept('A', 5_000)).toBe(false)
  })

  test('after an error the same code waits for the pause, though it stays in view, and another goes at once', () => {
    const accept = createDuplicateFilter()
    expect(accept('A', 0)).toBe(true)
    accept.retryAt(2_100)
    expect(accept('A', 100)).toBe(false)
    expect(accept('A', 2_000)).toBe(false)
    expect(accept('A', 2_100)).toBe(true)
    expect(accept('A', 2_200)).toBe(false)
    accept.retryAt(4_200)
    expect(accept('B', 2_300)).toBe(true)
    expect(accept('B', 4_500)).toBe(false)
  })
})

describe('verdictView', () => {
  const base: TicketVerdict = {
    result: 'NotValid',
    reason: null,
    ticket: null,
    usedAt: null,
    usedBy: null,
    otherScreening: null,
  }
  const now = new Date('2026-12-04T18:00:00Z')

  test('a ticket that the phone does not have is a doubt to solve at the box office, with the time of its list', () => {
    const listAt = '2026-12-24T18:42:00Z'
    expect(verdictView({ ...base, result: 'NotValid', reason: 'not_in_list', listAt }, now)).toEqual({
      tone: 'warn',
      title: 'Not on this phone’s list',
      detail: t.door.notInListWhy('19:42'),
      stays: true,
    })
  })

  test('verdictView maps each result and reason to tone and copy', () => {
    expect(verdictView({ ...base, result: 'Valid', ticket: { id: 't', row: 'F', number: 12 } }, now)).toEqual({
      tone: 'ok',
      title: t.door.valid,
      detail: t.door.seat('F', 12),
    })

    const usedAt = '2026-12-04T17:04:00Z'
    expect(verdictView({ ...base, result: 'AlreadyUsed', usedAt, usedBy: 'Lucía' }, now)).toEqual({
      tone: 'warn',
      title: t.door.alreadyUsed,
      detail: t.door.usedAtBy(formatTime(usedAt), 'Lucía'),
    })
    expect(verdictView({ ...base, result: 'AlreadyUsed', usedAt }, now).detail).toBe(t.door.usedAt(formatTime(usedAt)))

    for (const reason of ['forged', 'unknown', 'cancelled'] as const) {
      expect(verdictView({ ...base, reason }, now)).toEqual({
        tone: 'bad',
        title: t.door.notValid,
        detail: t.door.reasons[reason],
      })
    }

    const opensAt = '2026-12-04T19:15:00Z'
    expect(verdictView({ ...base, reason: 'not_open_yet', opensAt }, now)).toEqual({
      tone: 'warn',
      title: t.door.notOpenYet,
      detail: t.door.opensAt(formatTime(opensAt)),
    })

    const todayAt = '2026-12-04T20:00:00Z'
    expect(
      verdictView(
        {
          ...base,
          reason: 'other_screening',
          otherScreening: { movieTitle: 'X', startsAt: todayAt, hallName: 'Hall 2' },
        },
        now,
      ),
    ).toEqual({
      tone: 'bad',
      title: t.door.notValid,
      detail: `This ticket is for X, today at ${formatTime(todayAt)} in Hall 2.`,
    })

    const laterAt = '2026-12-06T20:00:00Z'
    expect(
      verdictView(
        {
          ...base,
          reason: 'other_screening',
          otherScreening: { movieTitle: 'X', startsAt: laterAt, hallName: 'Hall 2' },
        },
        now,
      ).detail,
    ).toBe(`This ticket is for X, ${formatDay(localDate(laterAt))} at ${formatTime(laterAt)} in Hall 2.`)

    expect(verdictView(base, now)).toEqual({ tone: 'bad', title: t.door.notValid, detail: t.door.reasons.other })
  })
})

describe('tokenFactory', () => {
  test('token factory reads the current token on every call', async () => {
    let current: string | null = 'first'
    const factory = tokenFactory(() => Promise.resolve(current))
    expect(await factory()).toBe('first')
    current = 'second'
    expect(await factory()).toBe('second')
    current = null
    expect(await factory()).toBe('')
  })
})
