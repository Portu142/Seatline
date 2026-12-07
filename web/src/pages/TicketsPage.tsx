import { useQuery } from '@tanstack/react-query'
import { useMemo, useState } from 'react'
import { Link } from 'react-router'
import { PdfDownloadButton } from '../components/PdfDownloadButton'
import { QrDialog } from '../components/QrDialog'
import { TicketRow } from '../components/TicketRow'
import { t } from '../i18n'
import { LoadError } from '../components/LoadError'
import { queryKeys } from '../lib/catalog'
import { formatDay, formatShortDate, formatTime, localDate } from '../lib/dates'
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

  return (
    <div className="max-w-3xl py-12">
      <h1 className="font-display text-6xl">{t.tickets.title}</h1>

      {tickets.isPending && (
        <p role="status" className="mt-6 text-ink-soft">
          {t.tickets.loading}
        </p>
      )}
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
          <div className="mt-3 space-y-6 opacity-60">
            {pastGroupsShown(grouped.past, showAllPast).map((group) => (
              <ScreeningGroup key={group.screening.id} group={group} now={now} onShowQr={setQrTicket} />
            ))}
          </div>
          {!showAllPast && grouped.past.length > pastGroupsShown(grouped.past, false).length && (
            <button type="button" className="btn-secondary mt-6" onClick={() => setShowAllPast(true)}>
              {t.tickets.showOlder(grouped.past.length - pastGroupsShown(grouped.past, false).length)}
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
}: {
  group: TicketGroup
  now: Date
  onShowQr: (ticket: Ticket) => void
}) {
  const { screening } = group
  // The PDF belongs to an order; a screening can hold tickets from more than one, and a fully
  // cancelled order has no PDF to offer.
  const orders = [
    ...new Map(group.tickets.filter((x) => x.status !== 'Cancelled').map((x) => [x.orderId, x.orderPaidAt])),
  ].sort((a, b) => Date.parse(a[1]) - Date.parse(b[1]))

  return (
    <article className="border-l-4 border-ticket bg-paper-2 px-4 py-4">
      <header>
        <h3 className="font-display text-3xl">{screening.movieTitle}</h3>
        <p className="mt-1 text-sm text-ink-soft">
          {formatDay(localDate(screening.startsAt))} · {formatTime(screening.startsAt)} ·{' '}
          {t.screeningForm.hallName(screening.hallName)}
        </p>
      </header>

      <ul className="mt-4 divide-y divide-rule border-y border-rule">
        {group.tickets.map((ticket) => (
          <TicketRow key={ticket.id} ticket={ticket} now={now} onShowQr={onShowQr} />
        ))}
      </ul>

      {orders.length > 0 && (
        <div className="mt-4 flex flex-wrap gap-3">
          {orders.map(([orderId, paidAt]) => (
            <PdfDownloadButton key={orderId} orderId={orderId}>
              {orders.length > 1
                ? t.tickets.pdfFor(`${formatShortDate(paidAt)}, ${formatTime(paidAt)}`)
                : t.tickets.downloadPdf}
            </PdfDownloadButton>
          ))}
        </div>
      )}
    </article>
  )
}
