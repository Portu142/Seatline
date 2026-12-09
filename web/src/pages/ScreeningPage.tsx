import { useMutation, useQuery, useQueryClient } from '@tanstack/react-query'
import { useCallback, useEffect, useMemo, useRef, useState } from 'react'
import { Link, useLocation, useNavigate, useParams } from 'react-router'
import { useAuth } from '../auth/useAuth'
import { HoldAction, HoldPanel } from '../components/HoldPanel'
import { MobileBuyBar } from '../components/MobileBuyBar'
import { PriceBreakdown } from '../components/PriceBreakdown'
import { Poster } from '../components/Poster'
import { RatingBadge } from '../components/RatingBadge'
import { SeatLegend, SeatMap } from '../components/SeatMap'
import { language, locale, t } from '../i18n'
import { LoadError } from '../components/LoadError'
import { ApiError } from '../lib/api'
import { queryKeys } from '../lib/catalog'
import { checkoutFailure } from '../lib/errors'
import { remainingSeconds, serverOffsetMs } from '../lib/countdown'
import { formatDay, formatTime, localDate } from '../lib/dates'
import { checkoutSelection, priceReady, pricingApi, totalToShow, type SeatTypeChoice } from '../lib/pricing'
import { purchaseApi, type MyHold, type SeatMap as SeatMapData, type SeatMapSeat } from '../lib/purchase'
import {
  MAX_SEATS,
  applyTakenSeats,
  clearPayingHold,
  clearSelection,
  heldOutside,
  holdRanOutOnReturn,
  holdStillMine,
  loadPayingHold,
  loadSelection,
  markPayingHold,
  saveSelection,
  toggleSeat,
} from '../lib/selection'
import { useSeatUpdates, type SeatChange } from '../lib/useSeatUpdates'

const euro = new Intl.NumberFormat(locale, { style: 'currency', currency: 'EUR' })

const seatOrder = (a: SeatMapSeat, b: SeatMapSeat) =>
  a.row.length - b.row.length || a.row.localeCompare(b.row) || a.number - b.number

/** Epoch milliseconds, refreshed every second while `active`. */
function useNow(active: boolean): number {
  const [now, setNow] = useState(() => Date.now())
  useEffect(() => {
    if (!active) return
    const timer = window.setInterval(() => setNow(Date.now()), 1000)
    return () => window.clearInterval(timer)
  }, [active])
  return active ? now : 0
}

export function ScreeningPage() {
  const { id = '' } = useParams()
  // A new screening id starts from a clean page: selection, notices and hold tracking are per screening.
  return <Screening key={id} id={id} />
}

function Screening({ id }: { id: string }) {
  const { status: authStatus } = useAuth()
  const signedIn = authStatus === 'authenticated'
  const navigate = useNavigate()
  const location = useLocation()
  const queryClient = useQueryClient()

  const screening = useQuery({ queryKey: queryKeys.screening(id), queryFn: () => purchaseApi.screening(id) })
  const seatMap = useQuery({ queryKey: queryKeys.seatMap(id), queryFn: () => purchaseApi.seatMap(id) })
  const myHold = useQuery({
    queryKey: queryKeys.myHold(id),
    queryFn: () => purchaseApi.myHold(id),
    enabled: signedIn,
  })

  const [selected, setSelected] = useState<string[]>(() => loadSelection(id))
  /** Ticket type per seat id; a seat without an entry has the default type. */
  const [typeChoices, setTypeChoices] = useState<Record<string, string>>({})
  /** The code the person applied (accepted or not); the quote says whether it counts. */
  const [coupon, setCoupon] = useState<string | null>(null)
  const [notice, setNotice] = useState<string | null>(null)
  const [closedBySale, setClosedBySale] = useState(false)
  /** Seats of the hold request in flight: their live "held" updates are ours, not someone else's. */
  const pendingSeats = useRef<ReadonlySet<string>>(new Set())

  const hold = signedIn ? (myHold.data ?? null) : null
  const holdSeatIds = useMemo(() => new Set(hold?.seats.map((seat) => seat.id) ?? []), [hold])

  // Ticket types and the server's price for the held seats. The quote is the source of the total while a hold exists.
  const ticketTypes = useQuery({
    queryKey: ['ticketTypes'],
    queryFn: pricingApi.ticketTypes,
    staleTime: 10 * 60_000,
    enabled: hold !== null,
  })
  const defaultTypeId = (ticketTypes.data?.find((type) => type.isDefault) ?? ticketTypes.data?.[0])?.id
  const effectiveChoices = useMemo(() => {
    const valid = new Set(ticketTypes.data?.map((type) => type.id))
    return Object.fromEntries(Object.entries(typeChoices).filter(([, typeId]) => valid.has(typeId)))
  }, [typeChoices, ticketTypes.data])
  const quoteSeats = useMemo<SeatTypeChoice[]>(
    () =>
      hold && defaultTypeId
        ? hold.seats.map((seat) => ({ seatId: seat.id, ticketTypeId: effectiveChoices[seat.id] ?? defaultTypeId }))
        : [],
    [hold, defaultTypeId, effectiveChoices],
  )
  const quoteHoldId = hold?.holdId
  const quote = useQuery({
    queryKey: ['quote', quoteHoldId, quoteSeats, coupon],
    queryFn: () => pricingApi.quote(quoteHoldId!, { seats: quoteSeats, couponCode: coupon }),
    enabled: quoteHoldId !== undefined && quoteSeats.length > 0,
    retry: false,
    // Keep the last total on screen while a change is priced, but never one from another hold.
    placeholderData: (previous, previousQuery) => (previousQuery?.queryKey[1] === quoteHoldId ? previous : undefined),
  })

  // Track the live hold during render (no effect needed): adopt its seats when arriving with an empty
  // selection (back from the payment page), and notice when a hold we had is gone.
  const [trackedHoldId, setTrackedHoldId] = useState<string | null>(null)
  if (hold && hold.holdId !== trackedHoldId) {
    setTrackedHoldId(hold.holdId)
    if (selected.length === 0) setSelected(hold.seats.map((seat) => seat.id))
  } else if (signedIn && myHold.data === null && trackedHoldId) {
    setTrackedHoldId(null)
    setSelected([])
    setNotice(t.screening.holdExpired)
  }

  // Back from the payment page (Stripe's cancel link, simulated Cancel, or Back): if the hold we left to pay for is no
  // longer our live hold, say so instead of showing an unexplained empty map. Decided once (during render, like the
  // tracking above), on my-hold data fetched after this page mounted; the stored marker is then dropped.
  const [payingMarker, setPayingMarker] = useState(() => loadPayingHold(id))
  const freshMyHold = signedIn && myHold.isFetchedAfterMount && !myHold.isFetching ? myHold.data : undefined
  if (payingMarker !== null && freshMyHold !== undefined) {
    setPayingMarker(null)
    if (holdRanOutOnReturn(payingMarker, freshMyHold)) setNotice(t.screening.holdExpired)
  }
  useEffect(() => {
    if (payingMarker === null) clearPayingHold(id)
  }, [id, payingMarker])

  useEffect(() => {
    saveSelection(id, selected)
  }, [id, selected])

  const seats = useMemo(() => seatMap.data?.seats ?? [], [seatMap.data])
  const seatsById = useMemo(() => new Map(seats.map((seat) => [seat.id, seat])), [seats])
  const mine = useMemo(() => {
    const ids = new Set(holdSeatIds)
    // The map flags seats of my holds; trust it unless my-hold already said I have none.
    if (signedIn && myHold.data !== null) for (const seat of seats) if (seat.heldByMe) ids.add(seat.id)
    return ids
  }, [holdSeatIds, seats, signedIn, myHold.data])
  const selectedSet = useMemo(() => new Set(selected), [selected])

  const seatName = useCallback(
    (seatId: string) => {
      const seat = seatsById.get(seatId)
      return seat ? t.screening.seatName(seat.row, seat.number) : seatId
    },
    [seatsById],
  )

  // Seats in my selection that someone else now holds or bought leave the selection, with a notice.
  // Runs whenever the map changes: on load (a selection restored after signing in) and on live updates.
  // Waits while my-hold is refetching: a seat held from my other tab is only known to be mine once it answers.
  const myHoldFetching = signedIn && myHold.isFetching
  useEffect(() => {
    if (!seatMap.data || myHoldFetching) return
    const taken = seatMap.data.seats
      .filter((seat) => seat.state !== 'available' && !mine.has(seat.id) && !pendingSeats.current.has(seat.id))
      .map((seat) => seat.id)
    const result = applyTakenSeats(selected, taken)
    if (result.dropped.length === 0) return
    setSelected(result.selected)
    setNotice(t.screening.taken(result.dropped.map((seatId) => seatName(seatId))))
  }, [seatMap.data, myHoldFetching, mine, selected, seatName])

  useSeatUpdates(
    id,
    (changes: SeatChange[]) => {
      const byId = new Map(changes.map((change) => [change.id, change.state]))
      queryClient.setQueryData<SeatMapData>(queryKeys.seatMap(id), (map) =>
        map
          ? {
              ...map,
              seats: map.seats.map((seat) => {
                const state = byId.get(seat.id)
                if (!state) return seat
                const ours = holdSeatIds.has(seat.id) || pendingSeats.current.has(seat.id)
                return { ...seat, state, heldByMe: state === 'held' && ours }
              }),
            }
          : map,
      )
      // Refetch my-hold when my hold lost a seat, or when a seat I do not know about became held: it may be a hold
      // I made in another tab, which must not read as "someone took your seat".
      if (
        signedIn &&
        (!holdStillMine(hold, changes) || heldOutside(new Set([...holdSeatIds, ...pendingSeats.current]), changes))
      ) {
        void queryClient.invalidateQueries({ queryKey: queryKeys.myHold(id) })
      }
    },
    () => {
      void queryClient.invalidateQueries({ queryKey: queryKeys.seatMap(id) })
      if (signedIn) void queryClient.invalidateQueries({ queryKey: queryKeys.myHold(id) })
    },
  )

  // How far the server clock is ahead of this device's, learnt when the hold was created (0 for a hold found on load).
  const [serverOffset, setServerOffset] = useState(0)
  const now = useNow(hold !== null)
  const remaining = hold && now > 0 ? remainingSeconds(hold.expiresAt, now, serverOffset) : null

  // The countdown reached zero: the hold is over for us even before the sweeper frees the seats.
  const expiredHoldId = remaining === 0 ? hold?.holdId : undefined
  useEffect(() => {
    if (!expiredHoldId) return
    queryClient.setQueryData<MyHold | null>(queryKeys.myHold(id), null)
    void queryClient.invalidateQueries({ queryKey: queryKeys.seatMap(id) })
  }, [expiredHoldId, id, queryClient])

  const holdMutation = useMutation({
    mutationFn: (seatIds: string[]) => purchaseApi.hold(id, seatIds),
    onMutate: (seatIds) => {
      pendingSeats.current = new Set(seatIds)
      setNotice(null)
    },
    onSuccess: (created) => {
      const next: MyHold = {
        holdId: created.holdId,
        seats: created.seats,
        expiresAt: created.expiresAt,
        pendingOrderId: null,
        pendingPaymentUrl: null,
      }
      queryClient.setQueryData<MyHold | null>(queryKeys.myHold(id), next)
      setServerOffset(serverOffsetMs(created.serverNow, Date.now()))
      setTrackedHoldId(created.holdId)
      setSelected(created.seats.map((seat) => seat.id))
    },
    onError: (error) => {
      if (error instanceof ApiError && error.status === 401) {
        navigate('/login', { state: { from: location.pathname } })
      } else if (error instanceof ApiError && error.status === 409 && error.body && 'takenSeatIds' in error.body) {
        const result = applyTakenSeats(selected, error.takenSeatIds)
        setSelected(result.selected)
        setNotice(t.screening.taken(result.dropped.map((seatId) => seatName(seatId))))
      } else if (error instanceof ApiError && error.status === 409) {
        setClosedBySale(true)
        setNotice(null)
      } else {
        setNotice(t.screening.holdFailed)
      }
    },
    onSettled: () => {
      pendingSeats.current = new Set()
      void queryClient.invalidateQueries({ queryKey: queryKeys.seatMap(id) })
    },
  })

  const payMutation = useMutation({
    // The coupon goes only when the last quote accepted it; the server prices again either way.
    mutationFn: (holdId: string) =>
      purchaseApi.checkout(holdId, language, checkoutSelection(quoteSeats, quote.data, coupon)),
    onSuccess: (checkout, holdId) => {
      // Coming back from the payment page, the page adopts the hold's seats; a paid order must not leave a
      // stale selection behind for the next visit. The marker lets the page say so if the hold ran out meanwhile.
      clearSelection(id)
      markPayingHold(id, holdId)
      window.location.assign(checkout.paymentUrl)
    },
    onError: (error) => {
      const failure = checkoutFailure(error)
      setNotice(failure.notice)
      if (failure.dropCoupon) setCoupon(null)
      if (failure.refreshTypes) void queryClient.invalidateQueries({ queryKey: ['ticketTypes'] })
      // 404: the hold is gone; my-hold tells the page so and the selection resets.
      if (failure.holdGone) {
        void queryClient.invalidateQueries({ queryKey: queryKeys.myHold(id) })
      }
    },
  })

  if (screening.isPending || seatMap.isPending) {
    return (
      // A full screen tall, like the page it stands in for, so the footer is not on screen before and pushed away after.
      <p role="status" className="min-h-screen py-12 text-ink-soft">
        {t.screening.loading}
      </p>
    )
  }
  const loadError = screening.error ?? seatMap.error
  if (loadError || !screening.data || !seatMap.data) {
    const notFound = loadError instanceof ApiError && loadError.status === 404
    return (
      <div className="py-12">
        {notFound ? (
          <p role="alert" className="alert">
            {t.screening.notFound}
          </p>
        ) : (
          <LoadError
            className="alert"
            message={t.screening.loadError}
            error={loadError}
            onRetry={() => {
              void screening.refetch()
              void seatMap.refetch()
            }}
          />
        )}
        <Link to="/" className="mt-6 inline-block text-sm font-medium underline underline-offset-4">
          {t.screening.back}
        </Link>
      </div>
    )
  }

  const show = screening.data
  const cancelled = show.status === 'Cancelled'
  const closed = cancelled || closedBySale
  const chosenSeats = selected
    .map((seatId) => seatsById.get(seatId))
    .filter((seat): seat is SeatMapSeat => seat !== undefined)
    .sort(seatOrder)
  const heldExactly =
    hold !== null && chosenSeats.length === holdSeatIds.size && chosenSeats.every((seat) => holdSeatIds.has(seat.id))

  const onToggle = (seatId: string) => {
    if (closed) return
    const result = toggleSeat(selected, seatId)
    setSelected(result.selected)
    setNotice(result.limitReached ? t.screening.limit(MAX_SEATS) : null)
  }

  const onContinue = () => {
    const seatIds = chosenSeats.map((seat) => seat.id)
    if (!signedIn) {
      saveSelection(id, seatIds)
      navigate('/login', { state: { from: location.pathname } })
      return
    }
    holdMutation.mutate(seatIds)
  }

  const fallbackTotal = euro.format(chosenSeats.length * show.price)
  const quoted = heldExactly ? quote.data : undefined
  const total = euro.format(totalToShow(quoted, chosenSeats.length, show.price))
  const panelRemaining = heldExactly ? remaining : null
  // While the quote prices the held seats, Pay waits for its current answer: the button must not name a stale or
  // fallback amount. Without a quote (no ticket types to choose from) the fallback is exactly what checkout charges.
  const quoteActive = heldExactly && quoteSeats.length > 0
  const payReady = priceReady(quoteActive, quote)
  const details =
    heldExactly && ticketTypes.data && ticketTypes.data.length > 0 ? (
      <PriceBreakdown
        seats={chosenSeats}
        types={ticketTypes.data}
        choices={effectiveChoices}
        onChoose={(seatId, typeId) => setTypeChoices((current) => ({ ...current, [seatId]: typeId }))}
        quote={quoted}
        fallbackTotal={fallbackTotal}
        couponCode={coupon}
        onApplyCoupon={setCoupon}
        onRemoveCoupon={() => setCoupon(null)}
      />
    ) : undefined
  // One primary action, shown by the desktop panel and the phone bar alike (only one of them is visible at a time).
  const action = closed ? null : (
    <HoldAction
      count={chosenSeats.length}
      total={total}
      remaining={panelRemaining}
      holdDiffers={hold !== null && !heldExactly}
      anonymous={authStatus === 'anonymous'}
      waiting={authStatus === 'loading'}
      holding={holdMutation.isPending}
      paying={payMutation.isPending || payMutation.isSuccess}
      priceReady={payReady}
      priceError={quoteActive && quote.isError ? quote.error : undefined}
      onRetryPrice={() => void quote.refetch()}
      onContinue={onContinue}
      onPay={() => hold && payMutation.mutate(hold.holdId)}
    />
  )

  return (
    <div className="pt-8 pb-0 sm:pt-12 lg:pb-16">
      <Link to="/" className="text-sm font-medium text-ink-soft transition-colors hover:text-ink">
        {t.screening.back}
      </Link>
      <header className="mt-3 flex gap-4 sm:gap-8">
        {/* Small poster on phones keeps the header short enough for the seat map to be one scroll away. Both are
            eager: only one shows per breakpoint and they share one URL, so the browser fetches the image once. */}
        <Poster
          title={show.movieTitle}
          posterUrl={show.posterUrl}
          size="sm"
          loading="eager"
          className="mt-1 shrink-0 sm:hidden"
        />
        <Poster
          title={show.movieTitle}
          posterUrl={show.posterUrl}
          size="lg"
          loading="eager"
          className="hidden shrink-0 sm:block"
        />
        <div className="min-w-0 flex-1">
          <h1 className="font-display text-[clamp(2rem,6vw,4.5rem)] break-words">{show.movieTitle}</h1>
          <p className="mt-2 flex flex-wrap items-center gap-x-4 gap-y-1 text-ink-soft">
            <span className="font-medium text-ink">
              {formatDay(localDate(show.startsAt))}, {formatTime(show.startsAt)}
            </span>
            <span>{t.screening.hall}</span>
            <span>{t.screening.perSeat(euro.format(show.price))}</span>
            {show.isSpectatorDay && <span className="font-medium text-ink">{t.pricing.spectatorDay}</span>}
            <span>{t.billboard.minutes(show.durationMinutes)}</span>
            <RatingBadge rating={show.ageRating} />
          </p>
          {show.synopsis && (
            <p className="mt-3 line-clamp-3 max-w-prose text-sm text-ink-soft sm:mt-4 sm:line-clamp-none sm:text-base">
              {show.synopsis}
            </p>
          )}
        </div>
      </header>

      {(closed || notice) && (
        <p role="alert" className="mt-6 alert">
          {cancelled ? t.screening.cancelled : closedBySale ? t.screening.closed : notice}
        </p>
      )}

      <div className="mt-8 lg:grid lg:grid-cols-[minmax(0,1fr)_18rem] lg:items-start lg:gap-12">
        <div className={closed ? 'opacity-60' : ''}>
          <SeatMap seats={seats} selected={selectedSet} mine={mine} onToggle={onToggle} readOnly={closed} />
          <SeatLegend />
        </div>
        <div className="hidden lg:sticky lg:top-6 lg:block">
          <HoldPanel
            seatNames={chosenSeats.map((seat) => t.screening.seatName(seat.row, seat.number))}
            total={total}
            remaining={panelRemaining}
            details={details}
            action={action}
          />
        </div>
      </div>
      <MobileBuyBar seats={chosenSeats} total={total} remaining={panelRemaining} details={details} action={action} />
    </div>
  )
}
