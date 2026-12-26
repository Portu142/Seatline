// @vitest-environment jsdom
import { vi } from 'vitest'
import { describeOfflineDoor } from './doorTestKit'

const camera = vi.hoisted(() => ({ read: (_code: string, _at: number): void => {} }))
vi.mock('../components/QrScanner', () => ({
  QrScanner: ({ onCode }: { onCode: typeof camera.read }) => {
    camera.read = onCode
    return null
  },
}))
vi.mock('../lib/useOccupancyUpdates', () => ({ useOccupancyUpdates: () => {} }))

describeOfflineDoor(
  {
    codeField: 'or type the code',
    check: 'Check',
    valid: 'Valid',
    used: 'Already used',
    usedDetail: 'Let in at 19:42 by Sara',
    cancelled: 'Ticket cancelled',
    tooEarly: 'Too early',
    forged: 'This code isn’t a Seatline ticket.',
    proof: 'Reduced: ask for proof',
    counter: (inside) => `${inside} of 3 inside`,
    ready: 'Ready to work offline.',
    listOf: 'List of 19:42.',
    preparing: 'Getting this phone ready to work offline…',
    notReady: 'Not ready to work offline yet. Missing: today’s list.',
    notSaved: 'Not ready to work offline yet. Missing: this page and the camera reader.',
    noReader: 'Not ready to work offline yet. Missing: the camera reader.',
    offline: 'Offline: this phone decides.',
    offlineWithoutList: 'Offline. This phone has no list for today, so it can’t check tickets.',
    offlineWithoutStore: 'Offline. This phone can’t save data, so it can’t check tickets.',
    cannotSave: 'This phone can’t save data. It won’t check tickets without a connection.',
    looking: 'Looking for a connection…',
    returning: 'Connected. This phone decides until everything is sent.',
    unsent: 'Some admissions could not be sent yet. This phone will try again.',
    waiting: '2 admissions to send.',
    waitingBySara: '2 admissions by Sara to send.',
    waitingByBoth: '2 admissions by Marcos and Sara to send.',
    allSent: 'All sent.',
    send: 'Send',
    sending: 'Sending…',
    notInList: 'Not on this phone’s list',
    notInListWhy:
      'It may be for another day, have been bought after 19:42, or not be valid. Check it at the box office.',
    errorWithoutList:
      'Could not check the ticket. Couldn’t reach Seatline. Check your connection and try again. This phone has no list for today.',
    errorNotSaved: 'Could not check the ticket. This phone couldn’t save it. Don’t let them in yet: scan it again.',
    screeningGone: 'This screening no longer exists or was cancelled. Choose another one.',
    tooMany: 'Could not check the ticket. Too many requests. Wait a minute and try again.',
    conflictHeading: '3 admissions to check',
    conflictButton: '3 to check',
    conflicts: [
      'Let in twiceDune · Row A · Seat 1Let in at 19:40 by Marcos and at 19:42 by Sara.',
      'Let in although cancelledDune · Row A · Seat 2Let in at 19:42 by Sara.',
      'Not recordedFilm of screening-evening · Row A · Seat 4Let in at 19:42 by Sara.Seatline has no record of this ticket for this screening.',
    ],
    close: 'Got it',
    signOut: 'Sign out',
    signOutTitle: 'Sign out?',
    signOutBody:
      '2 admissions have not been sent yet.If you sign out, they stay on this phone and are sent when someone signs in and opens Door on it.',
    stay: 'Stay signed in',
  },
  camera,
)
