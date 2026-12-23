import { useMutation, useQueries, useQueryClient } from '@tanstack/react-query'
import { useId, useState } from 'react'
import { DemoDataWarning } from '../../components/DemoDataWarning'
import { HoldAction, HoldPanel } from '../../components/HoldPanel'
import { LoadError } from '../../components/LoadError'
import { PriceBreakdown } from '../../components/PriceBreakdown'
import { SeatLegend, SeatMap } from '../../components/SeatMap'
import { language, locale, t, type Language } from '../../i18n'
import { catalogApi, queryKeys, type AdminScreening } from '../../lib/catalog'
import {
  counterApi,
  counterFailure,
  isValidEmail,
  openTicketsPdf,
  type CounterSale,
  type PaymentMethod,
} from '../../lib/counter'
import { formatDay, formatTime, localDate, nextDays } from '../../lib/dates'
import { useDemo } from '../../lib/demo'
import { hallName } from '../../lib/hallNames'
import { checkoutSelection, priceReady, totalToShow } from '../../lib/pricing'
import type { MyHold } from '../../lib/purchase'
import { useHeldSeats } from '../../lib/useHeldSeats'
import { useHoldPricing } from '../../lib/useHoldPricing'

const euro = new Intl.NumberFormat(locale, { style: 'currency', currency: 'EUR' })

/** How many days ahead the picker looks, today included. */
const DAYS_AHEAD = 7

/** The box office tab where staff sell seats at the counter: pick a screening, hold seats on the map, take payment. */
export function SellPage() {
  const [screening, setScreening] = useState<AdminScreening | null>(null)
  /** Bumped by "New sale": the sale starts again from a clean screen on the same screening. */
  const [sales, setSales] = useState(0)

  if (!screening) return <ScreeningPicker onPick={setScreening} />
  return (
    <SellScreening
      key={`${screening.id}:${sales}`}
      screening={screening}
      onChangeScreening={() => setScreening(null)}
      onNewSale={() => setSales((n) => n + 1)}
    />
  )
}

/** Today's and the coming days' Scheduled screenings that have not started, soonest first. */
function ScreeningPicker({ onPick }: { onPick: (screening: AdminScreening) => void }) {
  const [days] = useState(() => nextDays(DAYS_AHEAD))
  const results = useQueries({
    queries: days.map((date) => ({
      queryKey: queryKeys.adminScreenings(date),
      queryFn: () => catalogApi.adminScreenings(date),
    })),
  })

  const pending = results.some((result) => result.isPending)
  const failed = results.find((result) => result.isError)
  // The time of the freshest answer stands for "now": screenings that started before it are no longer sold.
  const asOf = Math.max(...results.map((result) => result.dataUpdatedAt))
  const open = results
    .flatMap((result) => result.data ?? [])
    .filter((s) => s.status === 'Scheduled' && Date.parse(s.startsAt) > asOf)
    .sort((a, b) => Date.parse(a.startsAt) - Date.parse(b.startsAt))

  return (
    <section aria-labelledby="sell-title">
      <h2 id="sell-title" className="font-display text-3xl">
        {t.sell.title}
      </h2>
      <p className="mt-1 text-ink-soft">{t.sell.choose}</p>
      {pending && (
        <p role="status" className="mt-6 text-ink-soft">
          {t.sell.loading}
        </p>
      )}
      {failed && (
        <LoadError
          className="mt-6 text-alert"
          message={t.sell.loadError}
          error={failed.error}
          onRetry={() => results.forEach((result) => void result.refetch())}
        />
      )}
      {!pending && !failed && open.length === 0 && <p className="mt-6 text-ink-soft">{t.sell.empty}</p>}
      {open.length > 0 && (
        <ul className="mt-4 divide-y divide-rule border-y border-rule">
          {open.map((s) => (
            <li key={s.id}>
              <button
                type="button"
                onClick={() => onPick(s)}
                className="flex w-full flex-wrap items-baseline gap-x-4 py-3.5 sm:flex-nowrap text-left transition-colors hover:bg-paper-2"
              >
                {/* On a phone the film takes a line of its own, under the rest. */}
                <span className="min-w-0 flex-1 break-words sm:max-w-48 sm:flex-none">
                  <span className="font-display text-2xl tabular-nums">{formatTime(s.startsAt)}</span>{' '}
                  <span className="ml-1 text-sm text-ink-soft">{hallName(s.hallName)}</span>
                </span>
                <span className="order-last w-full font-medium sm:order-none sm:w-auto sm:min-w-0 sm:flex-1">
                  {s.movieTitle}
                </span>
                <span className="text-sm text-ink-soft">{formatDay(localDate(s.startsAt))}</span>
                <span className="text-sm text-ink-soft tabular-nums">{euro.format(s.price)}</span>
              </button>
            </li>
          ))}
        </ul>
      )}
    </section>
  )
}

interface SellScreeningProps {
  screening: AdminScreening
  onChangeScreening: () => void
  onNewSale: () => void
}

function SellScreening({ screening, onChangeScreening, onNewSale }: SellScreeningProps) {
  const id = screening.id
  const emailId = useId()
  const queryClient = useQueryClient()
  const { publicDemo } = useDemo()

  const held = useHeldSeats(id, { signedIn: true, persistSelection: false })
  const { hold, chosenSeats, heldExactly, seatMap, seats, mine, selectedSet, remaining, holdMutation } = held
  const { ticketTypes, choices, chooseType, coupon, setCoupon, quoteSeats, quote } = useHoldPricing(
    hold,
    (holdId, selection) => counterApi.quote({ holdId, ...selection }),
    'counter-quote',
  )

  const [email, setEmail] = useState('')
  /** The language the tickets email is written in: the staff's choice, the interface language to start with. */
  const [emailLanguage, setEmailLanguage] = useState<Language>(language)
  const languageId = `${emailId}-language`
  const [sale, setSale] = useState<CounterSale | null>(null)
  const [printing, setPrinting] = useState(false)
  const [printError, setPrintError] = useState<string | null>(null)

  const emailOk = isValidEmail(email)

  const sell = useMutation({
    mutationFn: (paymentMethod: PaymentMethod) => {
      // The coupon goes only when the last quote accepted it; the server prices again either way.
      const selection = checkoutSelection(quoteSeats, quote.data, coupon)
      return counterApi.sell({
        holdId: hold!.holdId,
        seats: selection.seats,
        couponCode: selection.couponCode ?? undefined,
        paymentMethod,
        email: email.trim() || undefined,
        language: emailLanguage,
      })
    },
    onSuccess: (done) => {
      setSale(done)
      // The hold became the order: nothing of ours is held any more, and the seats are sold.
      queryClient.setQueryData<MyHold | null>(queryKeys.myHold(id), null)
      void queryClient.invalidateQueries({ queryKey: queryKeys.seatMap(id) })
    },
    onError: (error) => {
      const failure = counterFailure(error)
      held.setNotice(failure.notice)
      if (failure.dropCoupon) setCoupon(null)
      if (failure.refreshTypes) void queryClient.invalidateQueries({ queryKey: ['ticketTypes'] })
      if (failure.refreshMap) void queryClient.invalidateQueries({ queryKey: queryKeys.seatMap(id) })
      if (failure.refreshMap || failure.holdGone) void queryClient.invalidateQueries({ queryKey: queryKeys.myHold(id) })
    },
  })

  const print = async (orderId: string) => {
    setPrinting(true)
    setPrintError(null)
    try {
      await openTicketsPdf(orderId)
    } catch {
      setPrintError(t.sell.printFailed)
    } finally {
      setPrinting(false)
    }
  }

  const header = (
    <header className="flex flex-wrap items-baseline gap-x-4 gap-y-1">
      <h2 className="font-display text-3xl">{screening.movieTitle}</h2>
      <p className="text-ink-soft">
        {formatDay(localDate(screening.startsAt))}, {formatTime(screening.startsAt)} · {hallName(screening.hallName)} ·{' '}
        {t.screening.perSeat(euro.format(screening.price))}
      </p>
    </header>
  )

  if (sale) {
    return (
      <section className="max-w-xl">
        {header}
        <p role="status" className="mt-6 font-display text-2xl">
          {t.sell.done(sale.code)}
        </p>
        <p className="mt-4 text-sm text-ink-soft">{t.sell.sold}</p>
        <ul className="mt-1 flex flex-wrap gap-1.5">
          {sale.seats.map((s) => (
            <li
              key={`${s.row}${s.number}`}
              className="shrink-0 rounded-sm bg-ticket px-1.5 py-0.5 font-display text-lg text-on-ticket"
            >
              {t.screening.seatName(s.row, s.number)}
            </li>
          ))}
        </ul>
        <p className="mt-4 flex items-baseline justify-between border-t border-rule pt-3">
          <span className="text-sm text-ink-soft">{t.screening.total}</span>
          <span className="font-display text-3xl">{euro.format(sale.total)}</span>
        </p>
        {printError && (
          <p role="alert" className="mt-4 alert">
            {printError}
          </p>
        )}
        <div className="mt-6 flex flex-wrap gap-3">
          <button type="button" className="btn-primary" disabled={printing} onClick={() => void print(sale.orderId)}>
            {printing ? t.sell.printing : t.sell.print}
          </button>
          <button type="button" className="btn-secondary" onClick={onNewSale}>
            {t.sell.newSale}
          </button>
        </div>
      </section>
    )
  }

  const closed = held.closedBySale
  const fallbackTotal = euro.format(chosenSeats.length * screening.price)
  const quoted = heldExactly ? quote.data : undefined
  const total = euro.format(totalToShow(quoted, chosenSeats.length, screening.price))
  const panelRemaining = heldExactly ? remaining : null
  const isHeld = panelRemaining !== null && panelRemaining > 0
  // While the quote prices the held seats the pay buttons wait for its current answer, like Pay online.
  const quoteActive = heldExactly && quoteSeats.length > 0
  const payReady = priceReady(quoteActive, quote)
  const emailError = emailOk ? undefined : `${emailId}-error`
  const warningId = publicDemo ? `${emailId}-demo-warning` : undefined

  const details =
    heldExactly && ticketTypes.data && ticketTypes.data.length > 0 ? (
      <PriceBreakdown
        seats={chosenSeats}
        types={ticketTypes.data}
        choices={choices}
        onChoose={chooseType}
        quote={quoted}
        fallbackTotal={fallbackTotal}
        couponCode={coupon}
        onApplyCoupon={setCoupon}
        onRemoveCoupon={() => setCoupon(null)}
      />
    ) : undefined

  const payButtons = (
    <div className="space-y-3">
      <div>
        <label htmlFor={emailId} className="block text-sm text-ink-soft">
          {t.sell.emailLabel}
        </label>
        <input
          id={emailId}
          type="email"
          value={email}
          onChange={(event) => setEmail(event.target.value)}
          autoComplete="off"
          aria-invalid={emailOk ? undefined : true}
          aria-describedby={[emailError, warningId].filter(Boolean).join(' ') || undefined}
          className="field mt-1 w-full py-1.5 text-sm"
        />
        {warningId && <DemoDataWarning id={warningId} />}
        <label htmlFor={languageId} className="mt-2 block text-sm text-ink-soft">
          {t.sell.emailLanguage}
        </label>
        <select
          id={languageId}
          value={emailLanguage}
          onChange={(event) => setEmailLanguage(event.target.value as Language)}
          className="field mt-1 w-full py-1.5 text-sm"
        >
          <option value="en">{t.sell.languageEn}</option>
          <option value="es">{t.sell.languageEs}</option>
        </select>
        {!emailOk && (
          <p id={emailError} className="mt-1 text-sm text-alert">
            {t.sell.emailInvalid}
          </p>
        )}
      </div>
      {(['cash', 'card'] as const).map((method) => (
        <button
          key={method}
          type="button"
          className={method === 'cash' ? 'btn-primary w-full' : 'btn-secondary w-full'}
          disabled={sell.isPending || !payReady || !emailOk}
          onClick={() => sell.mutate(method)}
        >
          {sell.isPending && sell.variables === method
            ? t.sell.selling
            : method === 'cash'
              ? t.sell.paidCash
              : t.sell.paidCard}
        </button>
      ))}
      {quoteActive && quote.isError && (
        <LoadError
          className="text-sm text-alert"
          message={t.pricing.quoteFailed}
          error={quote.error}
          onRetry={() => void quote.refetch()}
        />
      )}
    </div>
  )

  const action = closed ? null : isHeld ? (
    payButtons
  ) : (
    // Not held yet: HoldAction's Continue holds the chosen seats (it also explains a selection that differs from the hold).
    <HoldAction
      count={chosenSeats.length}
      total={total}
      remaining={null}
      holdDiffers={hold !== null && !heldExactly}
      anonymous={false}
      waiting={false}
      holding={holdMutation.isPending}
      paying={false}
      onContinue={() => holdMutation.mutate(chosenSeats.map((seat) => seat.id))}
      onPay={() => {}}
    />
  )

  return (
    <section>
      <button type="button" onClick={onChangeScreening} className="text-sm font-medium text-ink-soft hover:text-ink">
        {t.sell.change}
      </button>
      <div className="mt-3">{header}</div>

      {(closed || held.notice) && (
        <p role="alert" className="mt-6 alert">
          {closed ? t.screening.closed : held.notice}
        </p>
      )}

      {seatMap.isPending && (
        <p role="status" className="mt-6 text-ink-soft">
          {t.screening.loading}
        </p>
      )}
      {seatMap.isError && (
        <LoadError
          className="mt-6 alert"
          message={t.screening.loadError}
          error={seatMap.error}
          onRetry={() => void seatMap.refetch()}
        />
      )}
      {seatMap.data && (
        <div className="mt-8 lg:grid lg:grid-cols-[minmax(0,1fr)_18rem] lg:items-start lg:gap-12">
          <div className={closed ? 'opacity-60' : ''}>
            <SeatMap
              hall={hallName(screening.hallName)}
              seats={seats}
              lines={seatMap.data.lines}
              columns={seatMap.data.columns}
              selected={selectedSet}
              mine={mine}
              onToggle={(seatId) => !closed && held.toggle(seatId)}
              readOnly={closed}
            />
            <SeatLegend />
          </div>
          <div className="mt-8 lg:sticky lg:top-6 lg:mt-0">
            <HoldPanel
              seatNames={chosenSeats.map((seat) => t.screening.seatName(seat.row, seat.number))}
              total={total}
              remaining={panelRemaining}
              details={details}
              action={action}
            />
          </div>
        </div>
      )}
    </section>
  )
}
