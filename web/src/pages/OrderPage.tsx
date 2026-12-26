import { useQuery, useQueryClient } from '@tanstack/react-query'
import { useEffect, useMemo, useState } from 'react'
import { Link, useParams } from 'react-router'
import { CancelOrderDialog } from '../components/CancelOrderDialog'
import { EmailViewerDialog } from '../components/EmailViewerDialog'
import { OrderLines } from '../components/OrderLines'
import { PdfDownloadButton } from '../components/PdfDownloadButton'
import { QrDialog } from '../components/QrDialog'
import { RefundList } from '../components/RefundList'
import { TicketRow } from '../components/TicketRow'
import { locale, t } from '../i18n'
import { ListSkeleton } from '../components/ListSkeleton'
import { LoadError } from '../components/LoadError'
import { queryKeys } from '../lib/catalog'
import { formatDay, formatTime, localDate } from '../lib/dates'
import { isClientError } from '../lib/errors'
import { hallName } from '../lib/hallNames'
import { usePageMeta } from '../lib/pageMeta'
import { purchaseApi, type Order } from '../lib/purchase'
import { clearPayingHold } from '../lib/selection'
import { EMAIL_WATCH_MS, emailSettled, seatOrder as ticketSeatOrder, ticketsApi, type Ticket } from '../lib/tickets'

const euro = new Intl.NumberFormat(locale, { style: 'currency', currency: 'EUR' })

const POLL_MS = 2000
const POLL_LIMIT_MS = 60_000
/** Cancellations close this long before the screening. */
const CANCEL_WINDOW_MS = 2 * 60 * 60 * 1000

const settling = (status: Order['status'] | undefined) => status === 'Pending' || status === 'Refunding'
/** Paid, or on its way to Refunded: a refund that outlives the first minute's polling still shows up. */
const watchable = (status: Order['status'] | undefined) => status === 'Paid' || status === 'Refunding'

const seatOrder = (a: Order['seats'][number], b: Order['seats'][number]) =>
  a.row.length - b.row.length || a.row.localeCompare(b.row) || a.number - b.number

export function OrderPage() {
  const { id = '' } = useParams()
  // A new order id starts its own 60-second polling window.
  return <OrderView key={id} id={id} />
}

function OrderView({ id }: { id: string }) {
  // The polling window opens on mount and again when a cancel succeeds (its refund settles within seconds).
  const [startedAt, setStartedAt] = useState(() => Date.now())
  const [gaveUp, setGaveUp] = useState(false)
  const [cancelling, setCancelling] = useState(false)

  const order = useQuery({
    queryKey: queryKeys.order(id),
    queryFn: () => purchaseApi.order(id),
    // Pending and Refunding settle within seconds; a Paid order whose confirmation email is not out yet cannot be
    // cancelled (cancellableUntil is null), so it is polled the same way until the button can appear.
    refetchInterval: (query) => {
      const data = query.state.data
      // The button can only appear while the cancellation window is still open.
      const canStillOpen =
        data?.status === 'Paid' &&
        !data.cancellableUntil &&
        Date.now() < Date.parse(data.screening.startsAt) - CANCEL_WINDOW_MS
      // A refund still on its way (a partial cancel leaves the order Paid) is watched until it lands.
      const refundPending = data?.refunds?.some((refund) => refund.status === 'Pending') ?? false
      const waiting = settling(data?.status) || canStillOpen || refundPending
      return waiting && Date.now() - startedAt < POLL_LIMIT_MS ? POLL_MS : false
    },
  })

  // The payment page came back here, not to the screening: its "hold ran out" marker is no longer needed.
  const screeningId = order.data?.screening.id
  useEffect(() => {
    if (screeningId) clearPayingHold(screeningId)
  }, [screeningId])

  const restartPolling = () => {
    setStartedAt(Date.now())
    setGaveUp(false)
  }

  const status = order.data?.status
  useEffect(() => {
    if (!settling(status)) return
    const timer = window.setTimeout(() => setGaveUp(true), Math.max(0, POLL_LIMIT_MS - (Date.now() - startedAt)))
    return () => window.clearTimeout(timer)
  }, [status, startedAt])

  // Until the confirmation email is Sent (or NotSent) a paid order can still be cancelled and refunded because the
  // email couldn't be delivered: reload the order, its tickets and the email status now and then so that shows.
  const queryClient = useQueryClient()
  const email = useQuery({
    queryKey: queryKeys.orderEmail(id),
    queryFn: () => ticketsApi.orderEmail(id),
    enabled: watchable(status),
    retry: false,
  })
  const watchingEmail = watchable(status) && !emailSettled(email.data?.status)
  useEffect(() => {
    if (!watchingEmail) return
    const timer = window.setInterval(() => {
      void queryClient.invalidateQueries({ queryKey: queryKeys.order(id) })
      void queryClient.invalidateQueries({ queryKey: queryKeys.tickets })
      void queryClient.invalidateQueries({ queryKey: queryKeys.orderEmail(id) })
    }, EMAIL_WATCH_MS)
    return () => window.clearInterval(timer)
  }, [watchingEmail, id, queryClient])

  usePageMeta(order.data && `${order.data.screening.movieTitle} · ${t.meta.order}`)

  if (order.isPending) {
    return (
      <div className="mx-auto min-h-screen max-w-xl py-10 sm:py-14">
        <div aria-hidden="true" className="h-12 w-2/3 rounded-sm bg-paper-2" />
        <ListSkeleton label={t.order.loading} className="mt-8" />
      </div>
    )
  }
  if (order.isError) {
    return (
      <div className="mx-auto max-w-xl py-10 sm:py-14">
        <h1 className="font-display text-5xl">{t.order.loadError}</h1>
        <LoadError
          className="alert mt-6"
          error={order.error}
          onRetry={isClientError(order.error) ? undefined : () => void order.refetch()}
        />
        <Link to="/tickets" className="btn-secondary mt-8 inline-block">
          {t.account.ticketsLink}
        </Link>
      </div>
    )
  }

  const data = order.data
  const screeningLink = `/screenings/${data.screening.id}`
  const hasLines = (data.lines?.length ?? 0) > 0
  const seats = [...data.seats].sort(seatOrder).map((seat) => t.screening.seatName(seat.row, seat.number))

  return (
    <section className="mx-auto max-w-xl py-10 sm:py-14">
      {settling(data.status) &&
        (gaveUp ? (
          <p role="status" className="alert">
            {data.status === 'Refunding' ? t.order.stillRefunding : t.order.stillConfirming}
          </p>
        ) : (
          <p role="status" className="font-display text-3xl">
            {data.status === 'Refunding' ? t.order.refunding : t.order.confirming}
          </p>
        ))}

      {data.status === 'Paid' && (
        <>
          <h1 className="font-display text-[clamp(2.25rem,5vw,3.5rem)]">{t.order.confirmed}</h1>
          <p className="mt-2 text-ink-soft">{t.order.confirmedLede}</p>
          <div className="mt-8 border-t-2 border-ink pt-4">
            <dl className="grid grid-cols-[auto_1fr] gap-x-6 gap-y-2">
              <dt className="text-ink-soft">{t.order.movie}</dt>
              <dd className="font-medium break-words">{data.screening.movieTitle}</dd>
              <dt className="text-ink-soft">{t.order.date}</dt>
              <dd className="font-medium">{formatDay(localDate(data.screening.startsAt))}</dd>
              <dt className="text-ink-soft">{t.order.time}</dt>
              <dd className="font-medium">{formatTime(data.screening.startsAt)}</dd>
              {data.screening.hallName && (
                <>
                  <dt className="text-ink-soft">{t.halls.label}</dt>
                  <dd className="font-medium [overflow-wrap:anywhere]">{hallName(data.screening.hallName)}</dd>
                </>
              )}
              {!hasLines && (
                <>
                  <dt className="text-ink-soft">{t.order.seats}</dt>
                  <dd className="font-medium">{seats.join(', ')}</dd>
                </>
              )}
            </dl>
            <OrderLines lines={data.lines} discount={data.discount} couponCode={data.couponCode} />
            <dl className="mt-4 grid grid-cols-[auto_1fr] gap-x-6 gap-y-2">
              <dt className="text-ink-soft">{t.order.total}</dt>
              <dd className="font-medium">{euro.format(data.amount)}</dd>
            </dl>
          </div>
          {data.cancellableUntil && (
            <div className="mt-6">
              <p className="text-ink-soft">
                {t.order.cancelUntil(formatDay(localDate(data.cancellableUntil)), formatTime(data.cancellableUntil))}
              </p>
              <button type="button" className="btn-secondary mt-3" onClick={() => setCancelling(true)}>
                {t.order.cancel}
              </button>
            </div>
          )}
          <OrderTickets orderId={data.id} />
          <RefundList refunds={data.refunds ?? []} />
          <Link to="/" className="btn-secondary mt-8 inline-block">
            {t.order.billboard}
          </Link>
        </>
      )}

      {/* Outside the cancellable block: a refusal refetches the order, which may stop being cancellable. */}
      <CancelOrderDialog
        order={data}
        open={cancelling}
        onClose={() => setCancelling(false)}
        onCancelled={restartPolling}
      />

      {data.status === 'Refunded' && (
        <>
          <h1 className="font-display text-[clamp(2.25rem,5vw,3.5rem)]">{t.order.refunded}</h1>
          {data.refundReason && <p className="mt-2 text-ink-soft">{t.order.refundReasons[data.refundReason]}</p>}
          <RefundList refunds={data.refunds ?? []} />
          <Link to="/" className="btn-secondary mt-8 inline-block">
            {t.order.billboard}
          </Link>
        </>
      )}

      {data.status === 'Expired' && (
        <>
          <h1 className="font-display text-[clamp(2.25rem,5vw,3.5rem)]">{t.order.expired}</h1>
          <p className="mt-2 text-ink-soft">{t.order.expiredBody}</p>
          <Link to={screeningLink} className="btn-primary mt-8 inline-block">
            {t.order.backToScreening}
          </Link>
        </>
      )}
    </section>
  )
}

/** The paid order's tickets with their QRs, the PDF and the confirmation email. */
function OrderTickets({ orderId }: { orderId: string }) {
  const [qrTicket, setQrTicket] = useState<Ticket | null>(null)
  const [emailOpen, setEmailOpen] = useState(false)
  const [now] = useState(() => new Date())
  const tickets = useQuery({ queryKey: queryKeys.tickets, queryFn: ticketsApi.list })

  // One order is one screening, so its tickets only need the seat order.
  const mine = useMemo(
    () => tickets.data?.filter((ticket) => ticket.orderId === orderId).sort(ticketSeatOrder) ?? null,
    [tickets.data, orderId],
  )

  // A list cached before this purchase may not hold its tickets yet; wait for the refetch.
  const loading = tickets.isPending || (mine?.length === 0 && tickets.isFetching)

  return (
    <section className="mt-10" aria-labelledby="order-tickets-heading">
      <h2 id="order-tickets-heading" className="font-display text-3xl">
        {t.order.yourTickets}
      </h2>

      {loading ? (
        <p role="status" className="mt-3 text-ink-soft">
          {t.order.ticketsLoading}
        </p>
      ) : tickets.isError ? (
        <LoadError
          className="alert mt-3"
          message={t.order.ticketsError}
          error={tickets.error}
          onRetry={() => void tickets.refetch()}
        />
      ) : (
        mine &&
        mine.length > 0 && (
          <ul className="mt-3 divide-y divide-rule border-y border-rule">
            {mine.map((ticket) => (
              <TicketRow key={ticket.id} ticket={ticket} now={now} onShowQr={setQrTicket} showPurchaseLink={false} />
            ))}
          </ul>
        )
      )}

      <div className="mt-6 flex flex-wrap items-start gap-3">
        <PdfDownloadButton orderId={orderId} />
        <button type="button" className="btn-secondary" onClick={() => setEmailOpen(true)}>
          {t.order.seeEmail}
        </button>
      </div>

      <QrDialog ticket={qrTicket} onClose={() => setQrTicket(null)} />
      <EmailViewerDialog orderId={orderId} open={emailOpen} onClose={() => setEmailOpen(false)} />
    </section>
  )
}
