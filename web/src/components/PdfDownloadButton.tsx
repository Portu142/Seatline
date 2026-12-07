import { useState, type ReactNode } from 'react'
import { t } from '../i18n'
import { humanError } from '../lib/errors'
import { downloadBlob, ticketsApi, ticketsPdfName } from '../lib/tickets'

interface PdfDownloadButtonProps {
  orderId: string
  /** What the button says when idle; "Download PDF" by default. */
  children?: ReactNode
  className?: string
}

/** Downloads the order's tickets PDF through an authenticated fetch (the API needs the bearer token). */
export function PdfDownloadButton({ orderId, children, className = 'btn-secondary' }: PdfDownloadButtonProps) {
  const [busy, setBusy] = useState(false)
  const [error, setError] = useState<string | null>(null)

  async function download() {
    setBusy(true)
    setError(null)
    try {
      downloadBlob(await ticketsApi.orderPdf(orderId), ticketsPdfName(orderId))
    } catch (e) {
      setError(humanError(e))
    } finally {
      setBusy(false)
    }
  }

  return (
    <div>
      <button type="button" className={className} disabled={busy} onClick={() => void download()}>
        {busy ? t.tickets.downloading : (children ?? t.tickets.downloadPdf)}
      </button>
      {error && (
        <p role="alert" className="alert mt-2">
          {t.tickets.pdfError} {error}
        </p>
      )}
    </div>
  )
}
