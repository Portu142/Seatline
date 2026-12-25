import { useMutation, useQuery, useQueryClient } from '@tanstack/react-query'
import { useCallback, useEffect, useRef, useState, type FormEvent } from 'react'
import { QrScanner } from '../components/QrScanner'
import { VerdictOverlay } from '../components/VerdictOverlay'
import { t } from '../i18n'
import { humanError } from '../lib/errors'
import { LoadError } from '../components/LoadError'
import { ApiError } from '../lib/api'
import { formatTime } from '../lib/dates'
import { cinemaDate, createDuplicateFilter, defaultScreening, doorApi, doorKeys, type TicketVerdict } from '../lib/door'
import { hallName } from '../lib/hallNames'
import { newScanId } from '../lib/offlineDoor/store'
import { useOccupancyUpdates } from '../lib/useOccupancyUpdates'

const CLOCK_TICK_MS = 60_000

interface Shown {
  /** Bumped per verdict so two verdicts in a row each get a fresh overlay and timer. */
  key: number
  verdict: TicketVerdict
  /** Where the code came from: a manual check puts the cursor back in the field afterwards. */
  manual: boolean
}

export function DoorPage() {
  const queryClient = useQueryClient()
  const [chosenId, setChosenId] = useState<string | null>(null)
  const [code, setCode] = useState('')
  const [shown, setShown] = useState<Shown | null>(null)
  const [error, setError] = useState<string | null>(null)
  const [shouldProcess] = useState(() => createDuplicateFilter())
  const inputRef = useRef<HTMLInputElement>(null)
  const verdictCount = useRef(0)
  // Set synchronously when a check starts (the camera can report again before React re-renders) and cleared when the
  // verdict is dismissed or the request fails. `busy` below is the rendered copy for the button.
  const busyRef = useRef(false)

  // The clock the default screening is chosen by; it ticks every minute so a tab left open all day moves on.
  const [now, setNow] = useState(() => new Date())
  useEffect(() => {
    const timer = window.setInterval(() => setNow(new Date()), CLOCK_TICK_MS)
    return () => window.clearInterval(timer)
  }, [])

  // The cinema's day: at midnight in Madrid the key changes and an open tab loads the new day's list.
  const day = cinemaDate(now)
  const screenings = useQuery({ queryKey: doorKeys.screenings(day), queryFn: () => doorApi.screenings(day) })

  const list = screenings.data ?? []
  // The hall of the screening last shown. The queue at this door is for it, so the page never leaves it on its own.
  const [hall, setHall] = useState<string | null>(null)
  // Until staff pick one, follow the default (see defaultScreening): the next show once it is 45 minutes away, else
  // the one in progress, else the next to start. The first one can be in any hall, the following ones in the same.
  const selected = list.find((s) => s.id === chosenId) ?? defaultScreening(list, now, hall)
  if (selected && selected.hallName !== hall) setHall(selected.hallName)

  const refetchCounters = useCallback(
    () => void queryClient.invalidateQueries({ queryKey: doorKeys.all }),
    [queryClient],
  )
  useOccupancyUpdates(selected ? [selected.id] : [], refetchCounters)

  const validate = useMutation({
    mutationFn: ({ screeningId, value }: { screeningId: string; value: string; manual: boolean }) =>
      doorApi.validate(screeningId, value, newScanId()),
    onSuccess: (verdict, { manual }) => {
      verdictCount.current += 1
      setShown({ key: verdictCount.current, verdict, manual })
      if (manual) setCode('')
      if (verdict.result === 'Valid') refetchCounters()
    },
    onError: (failure) => {
      busyRef.current = false
      if (failure instanceof ApiError && failure.status === 404) {
        setError(t.door.screeningGone)
        setChosenId(null)
        refetchCounters()
      } else {
        // No verdict came back (network or server error): let the camera retry the same code without moving it
        // away. A 429 keeps the filter, so a code held in view does not hammer the rate limit.
        if (!(failure instanceof ApiError) || failure.status >= 500) shouldProcess.reset()
        setError(`${t.door.checkFailed} ${humanError(failure)}`)
      }
    },
  })

  const busy = shown !== null || validate.isPending

  const check = (value: string, manual: boolean) => {
    const trimmed = value.trim()
    if (!selected || !trimmed || busyRef.current) return
    busyRef.current = true
    setError(null)
    validate.mutate({ screeningId: selected.id, value: trimmed, manual })
  }

  // Every camera read goes through the duplicate filter, told whether the door is busy: the code just sent stays quiet
  // while it is held in view, and the next guest's code is sent as soon as the door is free. Manual checks skip it.
  const onCameraCode = (value: string, readAt: number) => {
    if (shouldProcess(value, readAt, busyRef.current)) check(value, false)
  }

  const onSubmit = (event: FormEvent) => {
    event.preventDefault()
    check(code, true)
  }

  const onVerdictDone = () => {
    const wasManual = shown?.manual ?? false
    setShown(null)
    busyRef.current = false
    if (wasManual) inputRef.current?.focus()
  }

  return (
    <section aria-labelledby="door-heading" className="mx-auto max-w-xl py-4 sm:py-10">
      <h1 id="door-heading" className="font-display text-3xl sm:text-4xl">
        {t.door.title}
      </h1>

      {screenings.isPending && (
        <p role="status" className="text-ink-soft">
          {t.door.loading}
        </p>
      )}
      {screenings.isError && (
        <LoadError
          className="alert"
          message={t.door.loadError}
          error={screenings.error}
          onRetry={() => void screenings.refetch()}
        />
      )}
      {screenings.isSuccess && list.length === 0 && <p className="text-ink-soft">{t.door.empty}</p>}

      {selected && (
        <>
          <div className="mt-3 flex items-end justify-between gap-4">
            <label className="min-w-0 flex-1 text-sm font-medium text-ink-soft">
              {t.door.screening}
              <select
                value={selected.id}
                onChange={(event) => {
                  setChosenId(event.target.value)
                  setError(null)
                }}
                className="field font-semibold text-ink"
              >
                {list.map((s) => (
                  <option key={s.id} value={s.id}>
                    {t.door.option(s.movieTitle, formatTime(s.startsAt), hallName(s.hallName))}
                  </option>
                ))}
              </select>
            </label>
            <p className="shrink-0 text-right" aria-label={t.door.counter(selected.inside, selected.sold)}>
              <span aria-hidden="true">
                <span className="font-display text-4xl sm:text-5xl">{selected.inside}</span>
                <span className="font-display text-2xl text-ink-soft"> / {selected.sold}</span>
                <span className="block text-sm text-ink-soft">{t.door.inside}</span>
              </span>
            </p>
          </div>

          {now.getTime() < Date.parse(selected.opensAt) && (
            <p className="mt-2 text-sm text-ink-soft">{t.door.opensAtHint(formatTime(selected.opensAt))}</p>
          )}

          <div className="mt-4 sm:mt-5">
            <QrScanner onCode={onCameraCode} />
          </div>

          <form onSubmit={onSubmit} className="mt-5">
            <label htmlFor="door-code" className="text-sm font-medium text-ink-soft">
              {t.door.manualLabel}
            </label>
            <div className="mt-1 flex gap-2">
              <input
                ref={inputRef}
                id="door-code"
                value={code}
                onChange={(event) => setCode(event.target.value)}
                autoComplete="off"
                autoCapitalize="off"
                autoCorrect="off"
                spellCheck={false}
                enterKeyHint="go"
                maxLength={256}
                className="field mt-0 min-w-0 flex-1 font-mono text-sm"
              />
              <button type="submit" disabled={!code.trim() || busy} className="btn-primary shrink-0">
                {validate.isPending ? t.door.checking : t.door.check}
              </button>
            </div>
          </form>
        </>
      )}

      {error && (
        <p role="alert" className="mt-4 alert">
          {error}
        </p>
      )}

      {shown && <VerdictOverlay key={shown.key} verdict={shown.verdict} onDone={onVerdictDone} />}
    </section>
  )
}
