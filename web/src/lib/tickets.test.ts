import { describe, expect, test } from 'vitest'
import {
  EMAIL_PREPARING_LIMIT_MS,
  EMAIL_PREPARING_POLL_MS,
  emailSettled,
  displayStatus,
  groupByScreening,
  pastGroupsShown,
  preparingPollInterval,
  ticketsPdfName,
  type Ticket,
} from './tickets'

const now = Date.parse('2026-12-02T12:00:00Z')

function ticket(id: string, screeningId: string, startsAt: string, endsAt: string, row = 'A', number = 1): Ticket {
  return {
    id,
    orderId: 'o1',
    orderPaidAt: '2026-12-01T17:04:00Z',
    status: 'Valid',
    row,
    number,
    screening: { id: screeningId, movieTitle: `Movie ${screeningId}`, startsAt, endsAt, hallName: 'Hall 1' },
  }
}

describe('groupByScreening', () => {
  test('splits upcoming and past and orders them', () => {
    const later = ticket('1', 'later', '2026-12-05T20:00:00Z', '2026-12-05T22:00:00Z')
    const sooner = ticket('2', 'sooner', '2026-12-03T20:00:00Z', '2026-12-03T22:00:00Z')
    const oldest = ticket('3', 'oldest', '2026-11-20T20:00:00Z', '2026-11-20T22:00:00Z')
    const recent = ticket('4', 'recent', '2026-11-30T20:00:00Z', '2026-11-30T22:00:00Z')
    // Started but not finished yet still counts as upcoming (endsAt > now).
    const running = ticket('5', 'running', '2026-12-02T11:00:00Z', '2026-12-02T13:00:00Z')

    const { upcoming, past } = groupByScreening([later, oldest, sooner, recent, running], now)

    expect(upcoming.map((g) => g.screening.id)).toEqual(['running', 'sooner', 'later'])
    expect(past.map((g) => g.screening.id)).toEqual(['recent', 'oldest'])
  })

  test('sorts seats by row then number and groups by screening', () => {
    const s = ['2026-12-03T20:00:00Z', '2026-12-03T22:00:00Z'] as const
    const tickets = [
      ticket('a', 's1', s[0], s[1], 'E', 11),
      ticket('b', 's1', s[0], s[1], 'B', 3),
      ticket('c', 's1', s[0], s[1], 'E', 2),
      ticket('d', 's1', s[0], s[1], 'AA', 1),
    ]

    const { upcoming } = groupByScreening(tickets, now)

    expect(upcoming).toHaveLength(1)
    expect(upcoming[0].tickets.map((x) => `${x.row}${x.number}`)).toEqual(['B3', 'E2', 'E11', 'AA1'])
  })

  test('returns empty groups for no tickets', () => {
    expect(groupByScreening([], now)).toEqual({ upcoming: [], past: [] })
  })
})

describe('emailSettled', () => {
  test('only Sent and NotSent are final for the order', () => {
    expect(emailSettled('Sent')).toBe(true)
    expect(emailSettled('NotSent')).toBe(true)
    expect(emailSettled('Pending')).toBe(false)
    expect(emailSettled('Failed')).toBe(false)
    expect(emailSettled(undefined)).toBe(false)
  })
})

describe('preparingPollInterval', () => {
  test('polls for about two minutes, then stops', () => {
    expect(preparingPollInterval(now, now)).toBe(EMAIL_PREPARING_POLL_MS)
    expect(preparingPollInterval(now, now + EMAIL_PREPARING_LIMIT_MS - 1)).toBe(EMAIL_PREPARING_POLL_MS)
    expect(preparingPollInterval(now, now + EMAIL_PREPARING_LIMIT_MS)).toBe(false)
    expect(EMAIL_PREPARING_LIMIT_MS).toBe(120_000)
  })
})

describe('displayStatus', () => {
  const screening = ticket('t', 's', '2026-12-02T20:00:00Z', '2026-12-02T22:00:00Z')

  test('a valid ticket stays valid before the screening and while it runs', () => {
    expect(displayStatus(screening, new Date('2026-12-02T19:00:00Z'))).toBe('Valid')
    expect(displayStatus(screening, new Date('2026-12-02T21:00:00Z'))).toBe('Valid')
  })

  test('a valid ticket becomes not used once the screening has ended', () => {
    expect(displayStatus(screening, new Date('2026-12-02T22:00:00Z'))).toBe('NotUsed')
    expect(displayStatus(screening, new Date('2026-12-05T10:00:00Z'))).toBe('NotUsed')
  })

  test('used and cancelled tickets keep their status after the screening', () => {
    const later = new Date('2026-12-05T10:00:00Z')
    expect(displayStatus({ ...screening, status: 'Used' }, later)).toBe('Used')
    expect(displayStatus({ ...screening, status: 'Cancelled' }, later)).toBe('Cancelled')
  })
})

describe('pastGroupsShown', () => {
  const groups = Array.from({ length: 5 }, (_, i) => i)

  test('shows only the three most recent until expanded', () => {
    expect(pastGroupsShown(groups, false)).toEqual([0, 1, 2])
    expect(pastGroupsShown(groups, true)).toEqual(groups)
    expect(pastGroupsShown([0, 1], false)).toEqual([0, 1])
  })
})

describe('ticketsPdfName', () => {
  test('uses the last 8 hex digits of the order id, lower case', () => {
    expect(ticketsPdfName('0193B1C2-0000-7000-8000-00000A1B2C3D')).toBe('seatline-tickets-0a1b2c3d.pdf')
  })
})
