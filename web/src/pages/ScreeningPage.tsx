import { useMutation, useQuery, useQueryClient } from '@tanstack/react-query'
import { useEffect, useState } from 'react'
import { Link, useLocation, useNavigate, useParams } from 'react-router'
import { useAuth } from '../auth/useAuth'
import { HoldAction, HoldPanel } from '../components/HoldPanel'
import { MobileBuyBar } from '../components/MobileBuyBar'
import { PriceBreakdown } from '../components/PriceBreakdown'
import { Poster } from '../components/Poster'
import { RatingBadge } from '../components/RatingBadge'
import { ScreeningSkeleton } from '../components/ScreeningSkeleton'
import { SeatLegend, SeatMap } from '../components/SeatMap'
import { language, locale, t } from '../i18n'
import { LoadError } from '../components/LoadError'
import { ApiError } from '../lib/api'
import { queryKeys } from '../lib/catalog'
import { checkoutFailure } from '../lib/errors'
import { formatDay, formatTime, localDate } from '../lib/dates'
import { hallName } from '../lib/hallNames'
import { usePageMeta } from '../lib/pageMeta'
import { checkoutSelection, priceReady, pricingApi, totalToShow } from '../lib/pricing'
import { purchaseApi } from '../lib/purchase'
import {
  clearPayingHold,
  clearSelection,
  holdRanOutOnReturn,
  loadPayingHold,
  markPayingHold,
  saveSelection,
} from '../lib/selection'
import { useHeldSeats } from '../lib/useHeldSeats'
import { useHoldPricing } from '../lib/useHoldPricing'

const euro = new Intl.NumberFormat(locale, { style: 'currency', currency: 'EUR' })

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
  const {
    seatMap,
    myHold,
    hold,
    selectedSet,
    chosenSeats,
    heldExactly,
    toggle,
    setNotice,
    notice,
    closedBySale,
    seats,
    mine,
    remaining,
    holdMutation,
  } = useHeldSeats(id, {
    signedIn,
    persistSelection: true,
    onUnauthorized: () => navigate('/login', { state: { from: location.pathname } }),
  })
  // Ticket types and the server's price for the held seats. The quote is the source of the total while a hold exists.
  const {
    ticketTypes,
    choices: effectiveChoices,
    chooseType,
    coupon,
    setCoupon,
    quoteSeats,
    quote,
  } = useHoldPricing(hold, pricingApi.quote)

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

  const known = screening.data
  const missing = [screening.error, seatMap.error].some((error) => error instanceof ApiError && error.status === 404)
  usePageMeta(
    known?.movieTitle ?? (missing ? t.screening.notFound : undefined),
    known &&
      t.meta.screeningDescription(known.movieTitle, formatDay(localDate(known.startsAt)), formatTime(known.startsAt)),
    known !== undefined,
  )

  if (screening.isPending || seatMap.isPending) {
    return <ScreeningSkeleton />
  }
  const loadError = screening.error ?? seatMap.error
  if (loadError || !screening.data || !seatMap.data) {
    const notFound = loadError instanceof ApiError && loadError.status === 404
    return (
      <div className="py-12">
        {notFound ? (
          <div role="alert">
            <h1 className="font-display text-5xl">{t.screening.notFound}</h1>
            <p className="mt-4 text-ink-soft">{t.screening.notFoundHint}</p>
          </div>
        ) : (
          <>
            <h1 className="font-display text-5xl">{t.screening.loadError}</h1>
            <LoadError
              className="alert mt-6"
              error={loadError}
              onRetry={() => {
                void screening.refetch()
                void seatMap.refetch()
              }}
            />
          </>
        )}
        <Link to="/" className="btn-primary mt-8 inline-block">
          {t.screening.back}
        </Link>
      </div>
    )
  }

  const show = screening.data
  const cancelled = show.status === 'Cancelled'
  const closed = cancelled || closedBySale

  const onToggle = (seatId: string) => {
    if (closed) return
    toggle(seatId)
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
        onChoose={chooseType}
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
      anonymous={authStatus === 'anonymous' || authStatus === 'offline'}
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
    <div className={`pt-8 sm:pt-12 lg:pb-16 ${chosenSeats.length > 0 ? '' : 'pb-10'}`}>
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
        <div className="hidden shrink-0 sm:block">
          <Poster title={show.movieTitle} posterUrl={show.posterUrl} size="lg" loading="eager" />
        </div>
        <div className="min-w-0 flex-1">
          <h1 className="font-display text-[clamp(2rem,6vw,4.5rem)] break-words">{show.movieTitle}</h1>
          <p className="mt-2 flex flex-wrap items-center gap-x-4 gap-y-1 text-ink-soft">
            <span className="font-medium text-ink">
              {formatDay(localDate(show.startsAt))}, {formatTime(show.startsAt)}
            </span>
            <span className="min-w-0 [overflow-wrap:anywhere]">{hallName(show.hallName)}</span>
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
          <SeatMap
            hall={hallName(show.hallName)}
            seats={seats}
            lines={seatMap.data.lines}
            columns={seatMap.data.columns}
            selected={selectedSet}
            mine={mine}
            onToggle={onToggle}
            readOnly={closed}
          />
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
