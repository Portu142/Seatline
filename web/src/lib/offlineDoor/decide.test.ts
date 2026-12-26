import { afterEach, describe, expect, test, vi } from 'vitest'
import { codeHash, decide, serverNow } from './decide'
import { at, codeOf, dayList, EVENING, iso, NIGHT, screening, ticket } from './testKit'
import { DoorStoreError, type DoorTicketList } from './types'

const OPEN = at('19:30')
const seat = (n: number) => ({ id: `seat-${n}`, row: 'A', number: n })
const listOf = async (...tickets: Parameters<typeof ticket>[]) =>
  dayList({ tickets: await Promise.all(tickets.map((args) => ticket(...args))) })

afterEach(() => void vi.unstubAllGlobals())

describe('codeHash', () => {
  test('is the hash the API makes of the exact code, without the spaces around it', async () => {
    const code = codeOf(1)
    // sha256sum of the code.
    const expected = '225b974680eb333daa38e284307274e5fed861561b4b94fbbee0c89b3746a09c'
    expect(await codeHash(code)).toBe(expected)
    expect(await codeHash(`  ${code}\r\n`)).toBe(expected)
    expect(await codeHash(code.toLowerCase())).not.toBe(expected)
  })

  test('fails like a missing store on a page that is not secure', async () => {
    vi.stubGlobal('crypto', {})
    await expect(codeHash(codeOf(1))).rejects.toBeInstanceOf(DoorStoreError)
    await expect(decide({} as DoorTicketList, codeOf(1), EVENING, OPEN)).rejects.toBeInstanceOf(DoorStoreError)
  })
})

describe('decide', () => {
  test('valid, with the type and whether to ask for proof', async () => {
    const list = await listOf([1], [2, { typeName: 'Student', requiresProof: true }])
    expect(await decide(list, codeOf(1), EVENING, OPEN)).toEqual({
      result: 'Valid',
      reason: null,
      ticket: seat(1),
      usedAt: null,
      usedBy: null,
      otherScreening: null,
      opensAt: null,
      ticketType: { name: 'General', requiresProof: false },
    })
    expect(await decide(list, ` ${codeOf(2)}\n`, EVENING, OPEN)).toMatchObject({
      result: 'Valid',
      ticketType: { name: 'Student', requiresProof: true },
    })
  })

  test.each([
    ['other text', 'https://example.com'],
    ['nothing', ''],
    ['another version', codeOf(1).replace('SL1', 'SL2')],
    ['an upper-case id', `SL1.${'A'.repeat(32)}.${'a'.repeat(43)}`],
    ['a short id', `SL1.${'0'.repeat(31)}.${'a'.repeat(43)}`],
    ['a short signature', codeOf(1).slice(0, -1)],
    ['a long signature', `${codeOf(1)}a`],
    ['a signature with other characters', `${codeOf(1).slice(0, -1)}=`],
    ['a line before it', `x\n${codeOf(1)}`],
    ['a lower-case version', codeOf(1).replace('SL1', 'sl1')],
  ])('forged: %s', async (_, code) => {
    expect(await decide(await listOf([1]), code, EVENING, OPEN)).toMatchObject({
      result: 'NotValid',
      reason: 'forged',
      ticket: null,
    })
  })

  test('the shape of a ticket, but not on the list: says of when the list is', async () => {
    const list = await listOf([1])
    expect(await decide(list, codeOf(7), EVENING, OPEN)).toMatchObject({
      result: 'NotValid',
      reason: 'not_in_list',
      listAt: iso('19:42'),
      ticket: null,
    })
    // The same ticket in another case is another code, and the server would refuse it too.
    const swapped = codeOf(1).replace('aB3', 'Ab3')
    expect(await decide(list, swapped, EVENING, OPEN)).toMatchObject({ reason: 'not_in_list' })
  })

  const entry = { status: 'Used', usedAt: iso('19:20'), usedBy: 'Leo', usedScanId: 'scan-1' } as const

  test('already used, with when and by whom', async () => {
    expect(await decide(await listOf([1, entry]), codeOf(1), EVENING, OPEN)).toMatchObject({
      result: 'AlreadyUsed',
      reason: null,
      ticket: seat(1),
      usedAt: iso('19:20'),
      usedBy: 'Leo',
    })
  })

  test('used by this very scan: it is the same person, also if the door looks closed', async () => {
    const list = await listOf([1, entry], [2, { status: 'Used' }])
    expect(await decide(list, codeOf(1), EVENING, OPEN, 'scan-1')).toMatchObject({ result: 'Valid', usedBy: null })
    expect(await decide(list, codeOf(1), EVENING, at('18:00'), 'scan-1')).toMatchObject({ result: 'Valid' })
    expect(await decide(list, codeOf(1), EVENING, OPEN, 'scan-2')).toMatchObject({ result: 'AlreadyUsed' })
    // A ticket used by a scan without an id is nobody's own.
    expect(await decide(list, codeOf(2), EVENING, OPEN)).toMatchObject({ result: 'AlreadyUsed' })
  })

  test('of another screening, saying which', async () => {
    expect(await decide(await listOf([3, { screeningId: NIGHT }]), codeOf(3), EVENING, OPEN)).toMatchObject({
      result: 'NotValid',
      reason: 'other_screening',
      ticket: seat(3),
      otherScreening: { movieTitle: `Film of ${NIGHT}`, startsAt: iso('22:30'), hallName: 'Hall 1' },
    })
  })

  test('before the door opens, saying when, and from that moment valid', async () => {
    const list = await listOf([1])
    expect(await decide(list, codeOf(1), EVENING, at('19:15') - 1)).toMatchObject({
      result: 'NotValid',
      reason: 'not_open_yet',
      ticket: seat(1),
      opensAt: iso('19:15'),
    })
    expect(await decide(list, codeOf(1), EVENING, at('19:15'))).toMatchObject({ result: 'Valid' })
  })

  test.each([
    ['an hour ahead', 3_600_000],
    ['an hour behind', -3_600_000],
  ])('a phone %s opens the door when the server would', async (_, wrong) => {
    const list = { ...(await listOf([1])), clockOffset: -wrong }
    const phone = (time: number) => serverNow(list, time + wrong)
    expect(await decide(list, codeOf(1), EVENING, phone(at('19:14')))).toMatchObject({ reason: 'not_open_yet' })
    expect(await decide(list, codeOf(1), EVENING, phone(at('19:16')))).toMatchObject({ result: 'Valid' })
  })

  test('a cancelled ticket, and a valid one of a cancelled screening', async () => {
    const list = await listOf([1, { status: 'Cancelled' }], [3, { screeningId: NIGHT }])
    list.screenings = [list.screenings[0], screening(NIGHT, '22:30', '23:50', { cancelled: true })]
    for (const n of [1, 3]) {
      expect(await decide(list, codeOf(n), EVENING, OPEN)).toMatchObject({
        result: 'NotValid',
        reason: 'cancelled',
        ticket: seat(n),
      })
    }
  })

  test('with several reasons at once, the first of: cancelled, other screening, already used, not open yet', async () => {
    const list = await listOf(
      [1, { status: 'Cancelled', screeningId: NIGHT, usedAt: iso('19:20'), usedBy: 'Leo' }],
      [2, { ...entry, screeningId: NIGHT }],
      [3, entry],
    )
    const early = at('10:00')
    expect(await decide(list, codeOf(1), EVENING, early, 'scan-1')).toMatchObject({ reason: 'cancelled' })
    expect(await decide(list, codeOf(2), EVENING, early, 'scan-1')).toMatchObject({ reason: 'other_screening' })
    expect(await decide(list, codeOf(3), EVENING, early)).toMatchObject({ result: 'AlreadyUsed' })
  })
})
