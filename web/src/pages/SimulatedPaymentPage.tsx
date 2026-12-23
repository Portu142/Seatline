import { useMutation, useQuery, useQueryClient } from '@tanstack/react-query'
import { Link, useNavigate, useParams } from 'react-router'
import { locale, t } from '../i18n'
import { OrderLines } from '../components/OrderLines'
import { LoadError } from '../components/LoadError'
import { queryKeys } from '../lib/catalog'
import { formatDay, formatTime, localDate } from '../lib/dates'
import { isDemoRestarting } from '../lib/errors'
import { hallName } from '../lib/hallNames'
import { purchaseApi, type Order } from '../lib/purchase'

const euro = new Intl.NumberFormat(locale, { style: 'currency', currency: 'EUR' })

const seatOrder = (a: Order['seats'][number], b: Order['seats'][number]) =>
  a.row.length - b.row.length || a.row.localeCompare(b.row) || a.number - b.number

export function SimulatedPaymentPage() {
  const { orderId = '' } = useParams()
  const navigate = useNavigate()
  const queryClient = useQueryClient()

  const order = useQuery({ queryKey: queryKeys.order(orderId), queryFn: () => purchaseApi.order(orderId) })

  const pay = useMutation({
    mutationFn: () => purchaseApi.simulatedPay(orderId),
    onSuccess: (paid) => {
      queryClient.setQueryData(queryKeys.order(orderId), paid)
      navigate(`/orders/${orderId}`)
    },
  })

  const cancel = useMutation({
    mutationFn: () => purchaseApi.simulatedCancel(orderId),
    onSuccess: () => {
      const screeningId = order.data?.screening.id
      if (!screeningId) return
      // The hold survives a cancelled payment: the screening page shows it again, countdown intact.
      void queryClient.invalidateQueries({ queryKey: queryKeys.myHold(screeningId) })
      navigate(`/screenings/${screeningId}`)
    },
  })

  if (order.isPending) {
    return (
      <p role="status" className="py-12 text-ink-soft">
        {t.payment.loading}
      </p>
    )
  }
  if (order.isError) {
    return (
      <LoadError
        className="alert my-12"
        message={t.payment.loadError}
        error={order.error}
        onRetry={() => void order.refetch()}
      />
    )
  }

  const data = order.data
  const hasLines = (data.lines?.length ?? 0) > 0
  const busy = pay.isPending || cancel.isPending
  const seats = [...data.seats].sort(seatOrder).map((seat) => t.screening.seatName(seat.row, seat.number))

  return (
    <section className="mx-auto max-w-xl py-10 sm:py-14">
      <h1 className="font-display text-[clamp(2.25rem,5vw,3.5rem)]">{t.payment.title}</h1>

      <p role="note" className="mt-6 border-l-4 border-ticket bg-paper-2 px-4 py-3">
        <strong className="block font-semibold">{t.payment.notice}</strong>
        <span className="text-sm text-ink-soft">{t.payment.noticeBody}</span>
      </p>

      <h2 className="mt-8 text-sm font-semibold">{t.payment.summary}</h2>
      <div className="mt-2 border-t-2 border-ink pt-4">
        <p className="font-display text-3xl break-words">{data.screening.movieTitle}</p>
        <p className="mt-1 text-ink-soft [overflow-wrap:anywhere]">
          {formatDay(localDate(data.screening.startsAt))}, {formatTime(data.screening.startsAt)}
          {data.screening.hallName && ` · ${hallName(data.screening.hallName)}`}
        </p>
        <dl className="mt-4 grid grid-cols-[auto_1fr] gap-x-6 gap-y-1">
          {!hasLines && (
            <>
              <dt className="text-ink-soft">{t.payment.seats}</dt>
              <dd className="font-medium">{seats.join(', ')}</dd>
            </>
          )}
        </dl>
        <OrderLines lines={data.lines} discount={data.discount} couponCode={data.couponCode} />
        <dl className="mt-4 grid grid-cols-[auto_1fr] gap-x-6 gap-y-1">
          <dt className="text-ink-soft">{t.payment.total}</dt>
          <dd className="font-medium">{euro.format(data.amount)}</dd>
        </dl>
      </div>

      {data.status !== 'Pending' ? (
        <div className="mt-8">
          <p role="alert" className="alert">
            {t.payment.notPayable}
          </p>
          <Link to={`/orders/${orderId}`} className="btn-secondary mt-4 inline-block">
            {t.payment.viewOrder}
          </Link>
        </div>
      ) : (
        <>
          {(pay.isError || cancel.isError) && (
            <p role="alert" className="mt-6 alert">
              {isDemoRestarting(pay.isError ? pay.error : cancel.error)
                ? t.errors.demoRestarting
                : pay.isError
                  ? t.payment.payFailed
                  : t.payment.cancelFailed}
            </p>
          )}
          <div className="mt-8 flex flex-wrap gap-3">
            <button type="button" className="btn-primary" disabled={busy} onClick={() => pay.mutate()}>
              {pay.isPending ? t.payment.paying : t.payment.pay(euro.format(data.amount))}
            </button>
            <button type="button" className="btn-secondary" disabled={busy} onClick={() => cancel.mutate()}>
              {cancel.isPending ? t.payment.cancelling : t.payment.cancel}
            </button>
          </div>
        </>
      )}
    </section>
  )
}
