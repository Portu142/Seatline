import { useQuery } from '@tanstack/react-query'
import { useEffect, useState } from 'react'
import { Link, useParams } from 'react-router'
import { locale, t } from '../i18n'
import { queryKeys } from '../lib/catalog'
import { formatDay, formatTime, localDate } from '../lib/dates'
import { purchaseApi, type Order } from '../lib/purchase'
import { clearPayingHold } from '../lib/selection'

const euro = new Intl.NumberFormat(locale, { style: 'currency', currency: 'EUR' })

const POLL_MS = 2000
const POLL_LIMIT_MS = 60_000

const settling = (status: Order['status'] | undefined) => status === 'Pending' || status === 'Refunding'

const seatOrder = (a: Order['seats'][number], b: Order['seats'][number]) =>
  a.row.length - b.row.length || a.row.localeCompare(b.row) || a.number - b.number

export function OrderPage() {
  const { id = '' } = useParams()
  // A new order id starts its own 60-second polling window.
  return <OrderView key={id} id={id} />
}

function OrderView({ id }: { id: string }) {
  const [startedAt] = useState(() => Date.now())
  const [gaveUp, setGaveUp] = useState(false)

  const order = useQuery({
    queryKey: queryKeys.order(id),
    queryFn: () => purchaseApi.order(id),
    refetchInterval: (query) =>
      settling(query.state.data?.status) && Date.now() - startedAt < POLL_LIMIT_MS ? POLL_MS : false,
  })

  // The payment page came back here, not to the screening: its "hold ran out" marker is no longer needed.
  const screeningId = order.data?.screening.id
  useEffect(() => {
    if (screeningId) clearPayingHold(screeningId)
  }, [screeningId])

  const status = order.data?.status
  useEffect(() => {
    if (!settling(status)) return
    const timer = window.setTimeout(() => setGaveUp(true), Math.max(0, POLL_LIMIT_MS - (Date.now() - startedAt)))
    return () => window.clearTimeout(timer)
  }, [status, startedAt])

  if (order.isPending) {
    return (
      <p role="status" className="py-12 text-ink-soft">
        {t.order.loading}
      </p>
    )
  }
  if (order.isError) {
    return (
      <p role="alert" className="alert my-12">
        {t.order.loadError(order.error.message)}
      </p>
    )
  }

  const data = order.data
  const screeningLink = `/screenings/${data.screening.id}`
  const seats = [...data.seats].sort(seatOrder).map((seat) => t.screening.seatName(seat.row, seat.number))

  return (
    <section className="mx-auto max-w-xl py-10 sm:py-14">
      {settling(data.status) &&
        (gaveUp ? (
          <p role="status" className="alert">
            {t.order.stillConfirming}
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
              <dt className="text-ink-soft">{t.order.seats}</dt>
              <dd className="font-medium">{seats.join(', ')}</dd>
              <dt className="text-ink-soft">{t.order.total}</dt>
              <dd className="font-medium">{euro.format(data.amount)}</dd>
            </dl>
          </div>
          <Link to="/" className="btn-secondary mt-8 inline-block">
            {t.order.billboard}
          </Link>
        </>
      )}

      {data.status === 'Refunded' && (
        <>
          <h1 className="font-display text-[clamp(2.25rem,5vw,3.5rem)]">{t.order.refunded}</h1>
          {data.refundReason && <p className="mt-2 text-ink-soft">{t.order.refundReasons[data.refundReason]}</p>}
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
