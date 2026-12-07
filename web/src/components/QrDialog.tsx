import { useQuery } from '@tanstack/react-query'
import { Dialog } from './Dialog'
import { t } from '../i18n'
import { LoadError } from './LoadError'
import { queryKeys } from '../lib/catalog'
import { ticketsApi, type Ticket } from '../lib/tickets'

interface QrDialogProps {
  ticket: Ticket | null
  onClose: () => void
}

/** The ticket's QR, large on white so a scanner can read it from a phone held up at the door. */
export function QrDialog({ ticket, onClose }: QrDialogProps) {
  return (
    <Dialog open={ticket !== null} onClose={onClose} title={t.tickets.qrTitle}>
      {ticket && <QrBody ticket={ticket} />}
    </Dialog>
  )
}

function QrBody({ ticket }: { ticket: Ticket }) {
  const qr = useQuery({
    queryKey: queryKeys.ticketQr(ticket.id),
    queryFn: () => ticketsApi.qrSvg(ticket.id),
    staleTime: Infinity,
  })

  // The SVG is rendered through an <img> on a data URL, never injected as markup.
  const url = qr.data ? `data:image/svg+xml;charset=utf-8,${encodeURIComponent(qr.data)}` : null

  const seat = t.tickets.seat(ticket.row, ticket.number)

  return (
    <div className="text-center">
      <p className="font-display text-2xl">{ticket.screening.movieTitle}</p>
      <p className="mt-1 text-ink-soft">{seat}</p>
      <div className="mx-auto mt-4 flex aspect-square w-full max-w-sm items-center justify-center rounded bg-white p-4">
        {url ? (
          <img src={url} alt={t.tickets.qrAlt(seat, ticket.screening.movieTitle)} className="size-full" />
        ) : qr.isError ? (
          <LoadError
            className="text-sm text-[#b4232c]"
            message={t.tickets.qrError}
            error={qr.error}
            onRetry={() => void qr.refetch()}
          />
        ) : (
          <p role="status" className="text-sm text-[#4a4a4a]">
            {t.tickets.qrLoading}
          </p>
        )}
      </div>
      <p className="mt-4 text-sm text-ink-soft">{t.tickets.qrHelp}</p>
    </div>
  )
}
