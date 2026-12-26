import { useMutation, useQuery, useQueryClient } from '@tanstack/react-query'
import { useCallback, useEffect, useRef, useState, type FormEvent } from 'react'
import { useAuth } from '../auth/useAuth'
import { DoorConflicts } from '../components/DoorConflicts'
import { DoorConnection } from '../components/DoorConnection'
import { QrScanner } from '../components/QrScanner'
import { VerdictOverlay } from '../components/VerdictOverlay'
import { t } from '../i18n'
import { humanError } from '../lib/errors'
import { LoadError } from '../components/LoadError'
import { ApiError, isNoAnswer, type User } from '../lib/api'
import { formatTime } from '../lib/dates'
import { cinemaDate, createDuplicateFilter, defaultScreening, doorApi, doorKeys, type DoorScreening } from '../lib/door'
import { hallName } from '../lib/hallNames'
import { serverNow } from '../lib/offlineDoor/decide'
import { NoListError, type DoorState } from '../lib/offlineDoor/session'
import { DoorStoreError, type LocalVerdict } from '../lib/offlineDoor/types'
import { useOfflineDoor } from '../lib/offlineDoor/useOfflineDoor'
import { useOccupancyUpdates } from '../lib/useOccupancyUpdates'

const CLOCK_TICK_MS = 60_000

/** After an error, how long the camera waits to send the same code again while it stays in view. */
const RETRY_PAUSE_MS = 2_000

interface Shown {
  /** Bumped per verdict so two verdicts in a row each get a fresh overlay and timer. */
  key: number
  verdict: LocalVerdict
  /** Where the code came from: a manual check puts the cursor back in the field afterwards. */
  manual: boolean
}

/** Why a code got no verdict, for the staff. */
function checkError(failure: unknown, storeFailed: boolean): string {
  // The page's own time limit, and a session that could not be renewed, are a lack of connection too.
  const reason = (error: unknown) =>
    isNoAnswer(error) && !(error instanceof ApiError && error.status >= 500) ? t.errors.offline : humanError(error)
  const why = () => {
    if (failure instanceof NoListError) return `${reason(failure.cause)} ${t.door.noList}`
    if (!(failure instanceof DoorStoreError)) return reason(failure)
    return storeFailed ? `${t.errors.offline} ${t.door.cannotSave}` : t.door.notSaved
  }
  return `${t.door.checkFailed} ${why()}`
}

/** The screenings of the phone's own list. The selector has never offered the cancelled ones. */
const offered = (list: DoorState['list']): DoorScreening[] | null => list && list.screenings.filter((s) => !s.cancelled)

export function DoorPage() {
  const { user } = useAuth()
  return user && <Door staff={user} />
}

function Door({ staff }: { staff: User }) {
  const queryClient = useQueryClient()
  const { session, state, saved } = useOfflineDoor()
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
  const screenings = useQuery({
    queryKey: doorKeys.screenings(day),
    queryFn: () => doorApi.screenings(day),
    // Without a connection it has to fail, not wait for one.
    networkMode: 'always',
    // With that mode it would not be asked for when the connection returns.
    refetchOnReconnect: true,
  })

  // While the phone decides, the day and its counters are those of its own list, which has its admissions.
  const phoneDecides = !state.connected || (state.waiting.length > 0 && !state.storeFailed)
  const kept = offered(state.list)
  const list = (phoneDecides || !screenings.data ? kept : null) ?? screenings.data ?? []
  const clock = phoneDecides && state.list ? new Date(serverNow(state.list, now.getTime())) : now
  // The hall of the screening last shown. The queue at this door is for it, so the page never leaves it on its own.
  const [hall, setHall] = useState<string | null>(null)
  // Until staff pick one, follow the default (see defaultScreening): the next show once it is 45 minutes away, else
  // the one in progress, else the next to start. The first one can be in any hall, the following ones in the same.
  const selected = list.find((s) => s.id === chosenId) ?? defaultScreening(list, clock, hall)
  if (selected && selected.hallName !== hall) setHall(selected.hallName)

  const refetchCounters = useCallback(
    () => void queryClient.invalidateQueries({ queryKey: doorKeys.all }),
    [queryClient],
  )
  useOccupancyUpdates(selected ? [selected.id] : [], refetchCounters)

  // The list brings the counters too, so they do not go back when the server takes over from the phone.
  const { list: downloaded, connected } = state
  useEffect(() => {
    if (!connected || !downloaded) return
    const key = doorKeys.screenings(downloaded.date)
    const readAt = Date.parse(downloaded.asOf) - downloaded.clockOffset
    if (readAt < (queryClient.getQueryState(key)?.dataUpdatedAt ?? 0)) return
    queryClient.setQueryData(key, offered(downloaded), { updatedAt: readAt })
  }, [queryClient, connected, downloaded])

  const validate = useMutation({
    mutationFn: ({ screeningId, value }: { screeningId: string; value: string; manual: boolean }) =>
      session.check({ screeningId, code: value, staff }),
    // The phone decides when the browser knows that it is offline: the check must not wait for a connection.
    networkMode: 'always',
    onSuccess: (verdict, { manual }) => {
      verdictCount.current += 1
      setError(null)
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
        // away, after a pause. A 429 keeps the filter, so a code held in view does not hammer the rate limit.
        if (!(failure instanceof ApiError) || failure.status >= 500) shouldProcess.retryAt(Date.now() + RETRY_PAUSE_MS)
        setError(checkError(failure, session.state().storeFailed))
      }
    },
  })

  // On a small phone the error is under the fold, and it can say not to let somebody in.
  const errorRef = useRef<HTMLParagraphElement>(null)
  useEffect(() => {
    if (error) errorRef.current?.scrollIntoView?.({ block: 'nearest' })
  }, [error])

  const conflictsRef = useRef<HTMLHeadingElement>(null)
  const review = () => {
    conflictsRef.current?.scrollIntoView?.({ block: 'start' })
    conflictsRef.current?.focus({ preventScroll: true })
  }

  const busy = shown !== null || validate.isPending

  const check = (value: string, manual: boolean) => {
    const trimmed = value.trim()
    if (!selected || !trimmed || busyRef.current) return
    busyRef.current = true
    // The camera tries again by itself while the code is in view: the same error must not be read out each time.
    if (manual) setError(null)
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

      <DoorConnection
        state={state}
        saved={saved}
        staffId={staff.id}
        onSend={() => void session.catchUp()}
        onReview={review}
      />

      {screenings.isPending && !kept && (
        <p role="status" className="text-ink-soft">
          {t.door.loading}
        </p>
      )}
      {screenings.isError && !kept && (
        <LoadError
          className="alert"
          message={t.door.loadError}
          error={screenings.error}
          onRetry={() => void screenings.refetch()}
        />
      )}
      {(screenings.isSuccess || kept) && list.length === 0 && <p className="text-ink-soft">{t.door.empty}</p>}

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
            <p role="img" className="shrink-0 text-right" aria-label={t.door.counter(selected.inside, selected.sold)}>
              <span aria-hidden="true">
                <span className="font-display text-4xl sm:text-5xl">{selected.inside}</span>
                <span className="font-display text-2xl text-ink-soft"> / {selected.sold}</span>
                <span className="block text-sm text-ink-soft">{t.door.inside}</span>
              </span>
            </p>
          </div>

          {clock.getTime() < Date.parse(selected.opensAt) && (
            <p className="mt-2 text-sm text-ink-soft">{t.door.opensAtHint(formatTime(selected.opensAt))}</p>
          )}

          <div className="mt-4 sm:mt-5">
            <QrScanner onCode={onCameraCode} readerSaved={saved.reader} />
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
        <p ref={errorRef} role="alert" className="mt-4 scroll-mb-4 alert">
          {error}
        </p>
      )}

      <DoorConflicts headingRef={conflictsRef} conflicts={state.conflicts} onClose={session.closeConflict} />

      {shown && <VerdictOverlay key={shown.key} verdict={shown.verdict} onDone={onVerdictDone} />}
    </section>
  )
}
