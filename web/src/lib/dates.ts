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
