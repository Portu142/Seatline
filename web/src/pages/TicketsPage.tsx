import { useQuery } from '@tanstack/react-query'
import { useMemo, useState } from 'react'
import { Link } from 'react-router'
import { PdfDownloadButton } from '../components/PdfDownloadButton'
import { QrDialog } from '../components/QrDialog'
import { TicketRow } from '../components/TicketRow'
import { t } from '../i18n'
import { ListSkeleton } from '../components/ListSkeleton'
import { LoadError } from '../components/LoadError'
import { queryKeys } from '../lib/catalog'
import { formatDay, formatShortDate, formatTime, localDate } from '../lib/dates'
import { hallName } from '../lib/hallNames'
import { groupByScreening, pastGroupsShown, ticketsApi, type Ticket, type TicketGroup } from '../lib/tickets'

export function TicketsPage() {
  const [qrTicket, setQrTicket] = useState<Ticket | null>(null)
  const [showAllPast, setShowAllPast] = useState(false)
  const tickets = useQuery({ queryKey: queryKeys.tickets, queryFn: ticketsApi.list })

  const [now] = useState(() => new Date())
  const grouped = useMemo(
    () => (tickets.data ? groupByScreening(tickets.data, now.getTime()) : null),
    [tickets.data, now],
  )

  const hiddenPast = grouped && !showAllPast ? grouped.past.length - pastGroupsShown(grouped.past, false).length : 0

  return (
    <div className="max-w-3xl py-12">
      <h1 className="font-display text-6xl">{t.tickets.title}</h1>

      {tickets.isPending && <ListSkeleton label={t.tickets.loading} />}
      {tickets.isError && (
        <LoadError
          className="alert mt-6"
          message={t.tickets.loadError}
          error={tickets.error}
          onRetry={() => void tickets.refetch()}
        />
      )}

      {grouped && grouped.upcoming.length === 0 && grouped.past.length === 0 && (
        <div className="mt-6">
          <p className="text-ink-soft">{t.tickets.empty}</p>
          <Link to="/" className="btn-primary mt-4 inline-block">
            {t.tickets.browse}
          </Link>
        </div>
      )}

      {grouped && grouped.upcoming.length > 0 && (
        <section className="mt-10" aria-labelledby="upcoming-heading">
          <h2 id="upcoming-heading" className="text-sm font-semibold text-ink-soft">
            {t.tickets.upcoming}
          </h2>
          <div className="mt-3 space-y-6">
            {grouped.upcoming.map((group) => (
              <ScreeningGroup key={group.screening.id} group={group} now={now} onShowQr={setQrTicket} />
            ))}
          </div>
        </section>
      )}

      {grouped && grouped.past.length > 0 && (
        <section className="mt-12" aria-labelledby="past-heading">
          <h2 id="past-heading" className="text-sm font-semibold text-ink-soft">
            {t.tickets.past}
          </h2>
          <div className="mt-3 space-y-6">
            {pastGroupsShown(grouped.past, showAllPast).map((group) => (
              <ScreeningGroup key={group.screening.id} group={group} now={now} onShowQr={setQrTicket} past />
            ))}
          </div>
          {hiddenPast > 0 && (
            <button type="button" className="btn-secondary mt-6" onClick={() => setShowAllPast(true)}>
              {t.tickets.showOlder(hiddenPast)}
            </button>
          )}
        </section>
      )}

      <QrDialog ticket={qrTicket} onClose={() => setQrTicket(null)} />
    </div>
  )
}

function ScreeningGroup({
  group,
  now,
  onShowQr,
  past = false,
}: {
  group: TicketGroup
  now: Date
  onShowQr: (ticket: Ticket) => void
  past?: boolean
}) {
  const { screening } = group
  // The PDF belongs to an order; a screening can hold tickets from more than one, and a fully
  // cancelled order has no PDF to offer.
  const live = group.tickets.filter((x) => x.status !== 'Cancelled')
  const orders = [...new Map(live.map((x) => [x.orderId, x.orderPaidAt]))]
    .sort((a, b) => Date.parse(a[1]) - Date.parse(b[1]))
    .map(([orderId, paidAt]) => ({
      orderId,
      time: `${formatShortDate(paidAt)}, ${formatTime(paidAt)}`,
      seats: live.filter((x) => x.orderId === orderId).map((x) => `${x.row}${x.number}`),
    }))
  // Orders paid in the same minute would read the same, so those also name their seats.
  const label = (order: (typeof orders)[number]) => {
    const clash = orders.some((o) => o !== order && o.time === order.time)
    return t.tickets.pdfFor(clash ? `${order.time} · ${order.seats.join(', ')}` : order.time)
  }

  return (
    <article className={`border-l-4 px-4 py-4 ${past ? 'border-rule' : 'border-ticket bg-paper-2'}`}>
      <header>
        <h3 className={`font-display text-3xl ${past ? 'text-ink-soft' : ''}`}>{screening.movieTitle}</h3>
        <p className="mt-1 text-sm text-ink-soft">
          {formatDay(localDate(screening.startsAt))} · {formatTime(screening.startsAt)} · {hallName(screening.hallName)}
        </p>
      </header>

      <ul className="mt-4 divide-y divide-rule border-y border-rule">
        {group.tickets.map((ticket) => (
          <TicketRow key={ticket.id} ticket={ticket} now={now} onShowQr={onShowQr} />
        ))}
      </ul>

      {orders.length > 0 && (
        <div className="mt-4 flex flex-wrap gap-3">
          {orders.map((order) => (
            <PdfDownloadButton key={order.orderId} orderId={order.orderId}>
              {orders.length > 1 ? label(order) : t.tickets.downloadPdf}
            </PdfDownloadButton>
          ))}
        </div>
      )}
    </article>
  )
}
