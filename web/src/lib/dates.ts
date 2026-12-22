import { locale } from '../i18n'

const pad = (n: number) => String(n).padStart(2, '0')

const toDateString = (d: Date) => `${d.getFullYear()}-${pad(d.getMonth() + 1)}-${pad(d.getDate())}`

/** HH:mm in the viewer's local time. */
export function formatTime(iso: string): string {
  const d = new Date(iso)
  return `${pad(d.getHours())}:${pad(d.getMinutes())}`
}

/** "2 Dec" (or "2 dic") for an ISO instant, local time, in the interface language. */
export function formatShortDate(iso: string): string {
  return new Date(iso).toLocaleDateString(locale, { day: 'numeric', month: 'short' })
}

/** "Fri, 28 Nov" (or "vie, 28 nov") for a yyyy-MM-dd local date, in the interface language. */
export function formatDay(date: string): string {
  const [year, month, day] = date.split('-').map(Number)
  return new Date(year, month - 1, day).toLocaleDateString(locale, {
    weekday: 'short',
    day: 'numeric',
    month: 'short',
  })
}

/** `count` consecutive local days as yyyy-MM-dd, starting at `from`. */
export function nextDays(count: number, from: Date = new Date()): string[] {
  return Array.from({ length: count }, (_, i) =>
    toDateString(new Date(from.getFullYear(), from.getMonth(), from.getDate() + i)),
  )
}

/** Local yyyy-MM-dd + HH:mm to an ISO UTC instant. */
export function localToUtcIso(date: string, time: string): string {
  const [year, month, day] = date.split('-').map(Number)
  const [hours, minutes] = time.split(':').map(Number)
  return new Date(year, month - 1, day, hours, minutes).toISOString()
}

/** The viewer's local yyyy-MM-dd for an ISO instant. */
export function localDate(iso: string): string {
  return toDateString(new Date(iso))
}

const CINEMA_TIME_ZONE = 'Europe/Madrid'

const cinemaParts = new Intl.DateTimeFormat('en-CA', {
  timeZone: CINEMA_TIME_ZONE,
  year: 'numeric',
  month: '2-digit',
  day: '2-digit',
  hour: '2-digit',
  minute: '2-digit',
  hourCycle: 'h23',
})

function cinemaClock(instant: Date) {
  const p = Object.fromEntries(cinemaParts.formatToParts(instant).map((part) => [part.type, part.value]))
  return { date: `${p.year}-${p.month}-${p.day}`, time: `${p.hour}:${p.minute}` }
}

/** The cinema's (Europe/Madrid) yyyy-MM-dd and HH:mm for an ISO instant, whatever the device's time zone. */
export function cinemaFields(iso: string): { date: string; time: string } {
  return cinemaClock(new Date(iso))
}

/** Cinema yyyy-MM-dd + HH:mm (Europe/Madrid) to an ISO UTC instant, whatever the device's time zone. */
export function cinemaToUtcIso(date: string, time: string): string {
  const [year, month, day] = date.split('-').map(Number)
  const [hours, minutes] = time.split(':').map(Number)
  const wanted = Date.UTC(year, month - 1, day, hours, minutes)
  // Read the cinema's wall clock at a guess and shift by the difference; twice settles it across a DST change.
  let guess = wanted
  for (let i = 0; i < 2; i++) {
    const shown = cinemaClock(new Date(guess))
    const [sy, sm, sd] = shown.date.split('-').map(Number)
    const [sh, smin] = shown.time.split(':').map(Number)
    guess += wanted - Date.UTC(sy, sm - 1, sd, sh, smin)
  }
  return new Date(guess).toISOString()
}

/** HH:mm of an ISO instant in the cinema's time zone (Europe/Madrid), whatever the device's. */
export function formatCinemaTime(iso: string): string {
  return cinemaFields(iso).time
}

/** Consecutive cinema days (Europe/Madrid) as yyyy-MM-dd, from the cinema day of the given instant (now by default). */
export function cinemaDays(count: number, from: Date = new Date()): string[] {
  const [year, month, day] = cinemaClock(from).date.split('-').map(Number)
  return Array.from({ length: count }, (_, i) =>
    new Date(Date.UTC(year, month - 1, day + i)).toISOString().slice(0, 10),
  )
}
