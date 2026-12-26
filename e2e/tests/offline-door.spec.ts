import { expect, test as base, type APIRequestContext, type BrowserContext, type Page } from '@playwright/test'
import {
  accounts,
  apiLogin,
  buySeats,
  createCustomer,
  createDoorStaff,
  createHall,
  createMovie,
  createScreening,
  demoPassword,
  doorActivity,
  madridDay,
  madridTime,
  ticketAtTheDoor,
  ticketCode,
  ticketIds,
} from './support'

// The door without a connection, on the real API and the real web: its worker, its IndexedDB and its answers.
// `setOffline` also cuts the requests of the service worker, so what opens then is what the phone has.

// Meets the password rules; the accounts it opens live only in the throwaway e2e database.
const password = 'E2eOfflineDoor2026'

/** A phone is a browser context. When the test ends, however it ends, each one gets its connection back and is closed. */
const test = base.extend<{ openPhone: () => Promise<BrowserContext> }>({
  openPhone: async ({ browser }, use) => {
    const phones: BrowserContext[] = []
    await use(async () => {
      const phone = await browser.newContext({ viewport: { width: 375, height: 812 } })
      phones.push(phone)
      return phone
    })
    for (const phone of phones) {
      await phone.setOffline(false)
      await phone.close()
    }
  },
})

test.beforeEach(() => {
  // The door lists today's screenings only: a slot ten minutes out must not cross midnight in Madrid.
  const now = Date.now()
  test.skip(
    madridDay(new Date(now)) !== madridDay(new Date(now + 10 * 60_000)),
    'Within ten minutes of midnight in Madrid the screening would fall on the next cinema day; run it a little later.',
  )
})

interface Evening {
  adminToken: string
  title: string
  screeningId: string
  /** The codes of the tickets sold. */
  codes: string[]
  /** Adds a member of the door staff and returns their email. */
  staff: (name: string) => Promise<string>
}

/** A film of its own in a hall of its own, ten minutes from now, so the door is open; and the tickets sold for it. */
async function anEvening(request: APIRequestContext, name: string, seats: number): Promise<Evening> {
  const stamp = Date.now().toString(36)
  const title = `E2E ${name} ${stamp}`
  const adminToken = await apiLogin(request, accounts.admin)
  const hallId = await createHall(request, adminToken, `Offline ${stamp}`, ['SSSS', 'SSSS'])
  const movieId = await createMovie(request, adminToken, title)
  const screeningId = await createScreening(request, adminToken, movieId, 10, hallId)
  const customerToken = await createCustomer(request, `guest.${stamp}@e2e.test`, password, 'Offline Guest')
  await buySeats(request, customerToken, screeningId, seats)
  const codes = (await ticketIds(request, customerToken, screeningId)).map(ticketCode)
  expect(codes, 'the tickets sold').toHaveLength(seats)
  const staff = async (person: string) => {
    const email = `${person.toLowerCase().replaceAll(' ', '.')}.${stamp}@e2e.test`
    await createDoorStaff(request, adminToken, email, password, person)
    return email
  }
  return { adminToken, title, screeningId, codes, staff }
}

/** Signs in on a phone, opens the door for a screening and waits until it says that it can work offline. */
async function openTheDoor(phone: BrowserContext, email: string, screeningId: string): Promise<Page> {
  const page = await phone.newPage()
  await page.goto('/login')
  await page.getByLabel('Email').fill(email)
  await page.getByLabel('Password').fill(password)
  await page.getByRole('button', { name: 'Sign in' }).click()
  await expect(page).not.toHaveURL(/\/login/)
  await page.goto('/door')
  await chooseScreening(page, screeningId)
  await expect(page.getByText('Ready to work offline.')).toBeVisible({ timeout: 30_000 })
  return page
}

const chooseScreening = (page: Page, screeningId: string) => page.getByLabel('Screening').selectOption(screeningId)

const offlineNotice = (page: Page) => page.getByText('Offline: this phone decides.')

/** Checks a code by hand, closes the verdict and returns what it said. */
async function check(page: Page, code: string): Promise<{ verdict: string; screen: string }> {
  await page.getByLabel('or type the code').fill(code)
  await page.getByRole('button', { name: 'Check' }).click()
  const screen = page.getByRole('alert').filter({ has: page.getByRole('heading') })
  const [verdict, all] = await Promise.all([screen.getByRole('heading').textContent(), screen.textContent()])
  await page.keyboard.press('Escape')
  await expect(screen).toHaveCount(0)
  return { verdict: verdict ?? '', screen: all ?? '' }
}

/** The admissions that wait on the phone to be sent, straight from its IndexedDB. */
function waitingOn(page: Page): Promise<{ id: string; scannedAt: string }[]> {
  return page.evaluate(async () => {
    const done = <T>(request: IDBRequest<T>) =>
      new Promise<T>((resolve, reject) => {
        request.onsuccess = () => resolve(request.result)
        request.onerror = () => reject(request.error)
      })
    const db = await done(indexedDB.open('seatline-door'))
    const rows = await done<{ id: string; scannedAt: string; code: string | null }[]>(
      db.transaction('admissions').objectStore('admissions').getAll(),
    )
    db.close()
    // One that was sent has lost its code.
    return rows.filter(({ code }) => code !== null).map(({ id, scannedAt }) => ({ id, scannedAt }))
  })
}

test('a phone without a connection lets a ticket in once, also after a reload, and the server gets it', async ({
  openPhone,
  request,
}) => {
  const evening = await anEvening(request, 'Offline', 2)
  const [code, other] = evening.codes
  const phone = await openPhone()
  const page = await openTheDoor(phone, await evening.staff('Ana Offline'), evening.screeningId)

  await phone.setOffline(true)
  await expect(offlineNotice(page)).toBeVisible()
  expect((await check(page, code)).verdict).toBe('Valid')
  await expect(page.getByText('1 admission to send.')).toBeVisible()
  await expect(page.getByLabel('1 of 2 inside')).toBeVisible()
  const [scan, ...more] = await waitingOn(page)
  expect(more, 'other admissions waiting').toEqual([])

  // The page comes back from the phone, with what it had.
  const reopened = await page.reload()
  expect(reopened?.fromServiceWorker(), 'the page came from the phone').toBe(true)
  await expect(offlineNotice(page)).toBeVisible()
  await chooseScreening(page, evening.screeningId)
  const again = await check(page, code)
  expect(again.verdict).toBe('Already used')
  expect(again.screen).toContain(`Let in at ${madridTime(new Date(scan.scannedAt))} by Ana Offline`)
  expect(await waitingOn(page), 'what waits after the reload').toEqual([scan])
  expect((await ticketAtTheDoor(request, evening.adminToken, code)).status, 'before the connection').toBe('Valid')

  await phone.setOffline(false)
  await expect(page.getByText(/^(All sent|Ready to work offline)\.$/)).toBeVisible()
  expect(await waitingOn(page), 'what waits once sent').toEqual([])
  // Once, with the time of the scan and not that of the sending.
  const used = await ticketAtTheDoor(request, evening.adminToken, code)
  expect(used).toMatchObject({ status: 'Used', usedBy: 'Ana Offline', usedScanId: scan.id })
  // The server puts a scan of the future at its present, and its clock can go back a little: never after, seldom before.
  const recordedLate = Date.parse(used.usedAt!) - Date.parse(scan.scannedAt)
  expect(recordedLate, 'the time recorded, against that of the scan').toBeLessThanOrEqual(0)
  expect(recordedLate, 'the time recorded, against that of the scan').toBeGreaterThan(-5_000)
  expect((await ticketAtTheDoor(request, evening.adminToken, other)).status, 'the ticket nobody showed').toBe('Valid')
  expect(await doorActivity(request, evening.adminToken, evening.title), 'conflicts').toEqual([])
  await expect(page.getByLabel('1 of 2 inside')).toBeVisible()
  expect((await check(page, code)).verdict).toBe('Already used')
})

test('two phones without a connection let the same ticket in, and the second to return is told', async ({
  openPhone,
  page: office,
  request,
}) => {
  const evening = await anEvening(request, 'Twice', 1)
  const [code] = evening.codes
  const [anaPhone, benPhone] = [await openPhone(), await openPhone()]
  const ana = await openTheDoor(anaPhone, await evening.staff('Ana Twice'), evening.screeningId)
  const ben = await openTheDoor(benPhone, await evening.staff('Ben Twice'), evening.screeningId)

  await Promise.all([anaPhone.setOffline(true), benPhone.setOffline(true)])
  await expect(offlineNotice(ana)).toBeVisible()
  await expect(offlineNotice(ben)).toBeVisible()
  expect((await check(ana, code)).verdict).toBe('Valid')
  expect((await check(ben, code)).verdict).toBe('Valid')
  const [[anaScan], [benScan]] = [await waitingOn(ana), await waitingOn(ben)]
  // In order. Each phone has its own idea of the time of the server, so the first to scan can be the second here.
  const entries = [
    { at: anaScan.scannedAt, by: 'Ana Twice' },
    { at: benScan.scannedAt, by: 'Ben Twice' },
  ]
    .sort((a, b) => Date.parse(a.at) - Date.parse(b.at))
    .map(({ at, by }) => `at ${madridTime(new Date(at))} by ${by}`)
    .join(' and ')

  await anaPhone.setOffline(false)
  await expect.poll(async () => (await ticketAtTheDoor(request, evening.adminToken, code)).status).toBe('Used')
  await benPhone.setOffline(false)

  // Ben's phone names both entries, and keeps them until he closes them.
  const conflicts = ben.getByRole('region', { name: 'Admissions to check' })
  await expect(conflicts.getByRole('listitem')).toHaveCount(1)
  await expect(conflicts).toContainText('Let in twice')
  await expect(conflicts).toContainText(`${evening.title} · Row A · Seat 1`)
  await expect(conflicts).toContainText(`Let in ${entries}.`)
  await expect(ana.getByRole('region', { name: 'Admissions to check' })).toHaveCount(0)

  // The ticket is used once, by the scan that arrived first.
  expect(await ticketAtTheDoor(request, evening.adminToken, code)).toMatchObject({
    status: 'Used',
    usedBy: 'Ana Twice',
    usedScanId: anaScan.id,
  })
  expect(await doorActivity(request, evening.adminToken, evening.title)).toEqual(['door.repeated'])

  await office.goto('/login')
  await office.getByLabel('Email').fill(accounts.admin)
  await office.getByLabel('Password').fill(demoPassword)
  await office.getByRole('button', { name: 'Sign in' }).click()
  await expect(office.getByRole('button', { name: 'Sign out' })).toBeVisible()
  await office.goto('/admin/activity')
  await office.getByLabel('Kind').selectOption({ label: 'Door' })
  const line = office.getByText(`${evening.title}, row A, seat 1: let in twice`)
  await expect(line).toHaveCount(1)
  await expect(line).toContainText(entries)

  await conflicts.getByRole('button', { name: /^Got it/ }).click()
  await expect(conflicts).toHaveCount(0)
})

test('two tabs of one phone without a connection let each ticket in once', async ({ openPhone, request }) => {
  const evening = await anEvening(request, 'Tabs', 4)
  const phone = await openPhone()
  const first = await openTheDoor(phone, await evening.staff('Ana Tabs'), evening.screeningId)
  const second = await phone.newPage()
  await second.goto('/door')
  await chooseScreening(second, evening.screeningId)
  await expect(second.getByText('Ready to work offline.')).toBeVisible({ timeout: 30_000 })

  await phone.setOffline(true)
  await expect(offlineNotice(first)).toBeVisible()
  await expect(offlineNotice(second)).toBeVisible()
  // Both at once, several times: whichever tab is first, the store gives the ticket to one.
  for (const code of evening.codes) {
    const verdicts = await Promise.all([check(first, code), check(second, code)])
    expect(verdicts.map(({ verdict }) => verdict).sort()).toEqual(['Already used', 'Valid'])
  }
  const scans = await waitingOn(first)
  expect(scans).toHaveLength(evening.codes.length)
  expect(await waitingOn(second), 'the same store').toEqual(scans)

  // What one tab let in stays when it is closed, and the other sends it.
  await first.close()
  await phone.setOffline(false)
  await expect.poll(() => waitingOn(second)).toEqual([])
  for (const code of evening.codes) {
    expect(await ticketAtTheDoor(request, evening.adminToken, code)).toMatchObject({
      status: 'Used',
      usedBy: 'Ana Tabs',
    })
  }
  expect(await doorActivity(request, evening.adminToken, evening.title), 'conflicts').toEqual([])
  await expect(second.getByRole('region', { name: 'Admissions to check' })).toHaveCount(0)
})
