import { useQuery } from '@tanstack/react-query'
import { useEffect, useState } from 'react'
import { Dialog } from './Dialog'
import { PdfDownloadButton } from './PdfDownloadButton'
import { t } from '../i18n'
import { LoadError } from './LoadError'
import { ApiError } from '../lib/api'
import { queryKeys } from '../lib/catalog'
import { EMAIL_PREPARING_LIMIT_MS, preparingPollInterval, ticketsApi, type OrderEmail } from '../lib/tickets'

/** Where the email is read from when it is not the customer's own copy of the order (the admin endpoint). */
export interface EmailSource {
  queryKey: readonly unknown[]
  load: () => Promise<OrderEmail>
  /** The dialog heading, in place of the customer's "Your confirmation email". */
  title: string
}

interface EmailViewerDialogProps {
  orderId: string
  open: boolean
  onClose: () => void
  /** Reads the email through another endpoint; the attachment is then shown by name, not downloadable. */
  source?: EmailSource
}

/** The email exactly as stored: subject, recipient, body and the PDF attachment. */
export function EmailViewerDialog({ orderId, open, onClose, source }: EmailViewerDialogProps) {
  return (
    <Dialog open={open} onClose={onClose} title={source?.title ?? t.emailViewer.title} size="wide">
      {open && <EmailBody orderId={orderId} source={source} />}
    </Dialog>
  )
}

const notStoredYet = (error: unknown) => error instanceof ApiError && error.status === 404

function EmailBody({ orderId, source }: { orderId: string; source?: EmailSource }) {
  // Opening the dialog again starts a new waiting window.
  const [startedAt] = useState(() => Date.now())
  const [gaveUp, setGaveUp] = useState(false)
  const email = useQuery({
    queryKey: source?.queryKey ?? queryKeys.orderEmail(orderId),
    queryFn: source?.load ?? (() => ticketsApi.orderEmail(orderId)),
    // 404 means the body isn't stored yet (rendering is retried by the sender): ask again shortly, for a while.
    retry: (count, error) => !notStoredYet(error) && count < 2,
    refetchInterval: (query) =>
      !source && notStoredYet(query.state.error) && !gaveUp ? preparingPollInterval(startedAt, Date.now()) : false,
  })

  // Only the customer's copy is still being rendered; a 404 from another source is final.
  const preparing = !source && email.isError && notStoredYet(email.error)
  useEffect(() => {
    if (!preparing) return
    const left = Math.max(0, EMAIL_PREPARING_LIMIT_MS - (Date.now() - startedAt))
    const timer = window.setTimeout(() => setGaveUp(true), left)
    return () => window.clearTimeout(timer)
  }, [preparing, startedAt])

  if (email.isPending) {
    return (
      <p role="status" className="text-ink-soft">
        {t.emailViewer.loading}
      </p>
    )
  }
  if (email.isError) {
    if (source && notStoredYet(email.error)) {
      return (
        <p role="status" className="text-ink-soft">
          {t.emails.neverRendered}
        </p>
      )
    }
    return preparing ? (
      <p role="status" className="text-ink-soft">
        {gaveUp ? t.emailViewer.notAvailableYet : t.emailViewer.preparing}
      </p>
    ) : (
      <LoadError
        className="alert"
        message={t.emailViewer.loadError}
        error={email.error}
        onRetry={() => void email.refetch()}
      />
    )
  }

  const data = email.data
  const statusNote = {
    NotSent: t.emailViewer.notSent,
    Pending: t.emailViewer.stillSending,
    Failed: t.emailViewer.failed,
    Withdrawn: t.emailViewer.withdrawn,
    Sent: null,
  }[data.status]
  return (
    <div>
      {statusNote && <p className="mb-4 rounded border-l-4 border-ticket bg-paper-2 px-3 py-2 text-sm">{statusNote}</p>}
      <dl className="grid grid-cols-[auto_1fr] gap-x-4 gap-y-1 text-sm">
        <dt className="text-ink-soft">{t.emailViewer.to}</dt>
        <dd className="font-medium break-all">{data.to}</dd>
        <dt className="text-ink-soft">{t.emailViewer.subject}</dt>
        <dd className="font-medium break-words">{data.subject}</dd>
        <dt className="self-center text-ink-soft">{t.emailViewer.attachment}</dt>
        <dd>
          {source ? (
            <span className="font-medium break-all">{data.attachmentName}</span>
          ) : (
            <PdfDownloadButton orderId={orderId} className="font-medium text-ink underline underline-offset-2">
              {data.attachmentName}
            </PdfDownloadButton>
          )}
        </dd>
      </dl>
      {/* Empty sandbox: the email can't run scripts, submit forms or navigate. Its images are data: URIs. */}
      <iframe
        title={t.emailViewer.frameTitle}
        srcDoc={data.html}
        sandbox=""
        className="mt-4 h-[60vh] w-full rounded border border-rule bg-white"
      />
    </div>
  )
}
