import { useQuery } from '@tanstack/react-query'
import { useMemo, useState } from 'react'
import { Link } from 'react-router'
import { PdfDownloadButton } from '../components/PdfDownloadButton'
import { QrDialog } from '../components/QrDialog'
import { TicketRow } from '../components/TicketRow'
import { t } from '../i18n'
import { LoadError } from '../components/LoadError'
import { queryKeys } from '../lib/catalog'
import { formatDay, formatTime, localDate } from '../lib/dates'
import { groupByScreening, ticketsApi, type Ticket, type TicketGroup } from '../lib/tickets'

export function TicketsPage() {
  const [qrTicket, setQrTicket] = useState<Ticket | null>(null)
  const tickets = useQuery({ queryKey: queryKeys.tickets, queryFn: ticketsApi.list })

  const [now] = useState(() => Date.now())
  const grouped = useMemo(() => (tickets.data ? groupByScreening(tickets.data, now) : null), [tickets.data, now])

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
              <ScreeningGroup key={group.screening.id} group={group} onShowQr={setQrTicket} />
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
            {grouped.past.map((group) => (
              <ScreeningGroup key={group.screening.id} group={group} onShowQr={setQrTicket} />
            ))}
          </div>
        </section>
      )}

      <QrDialog ticket={qrTicket} onClose={() => setQrTicket(null)} />
    </div>
  )
}

function ScreeningGroup({ group, onShowQr }: { group: TicketGroup; onShowQr: (ticket: Ticket) => void }) {
  const { screening } = group
  // The PDF belongs to an order; a screening can hold tickets from more than one, and a fully
  // cancelled order has no PDF to offer.
  const orderIds = [...new Set(group.tickets.filter((x) => x.status !== 'Cancelled').map((x) => x.orderId))]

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
          <TicketRow key={ticket.id} ticket={ticket} onShowQr={onShowQr} />
        ))}
      </ul>

      {orderIds.length > 0 && (
        <div className="mt-4 flex flex-wrap gap-3">
          {orderIds.map((orderId) => (
            <PdfDownloadButton key={orderId} orderId={orderId}>
              {t.tickets.downloadPdf}
              {orderIds.length > 1 && ` (${orderId.replaceAll('-', '').slice(0, 8)})`}
            </PdfDownloadButton>
          ))}
        </div>
      )}
    </article>
  )
}
