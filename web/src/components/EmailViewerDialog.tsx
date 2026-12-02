import { useQuery } from '@tanstack/react-query'
import { Dialog } from './Dialog'
import { PdfDownloadButton } from './PdfDownloadButton'
import { t } from '../i18n'
import { ApiError } from '../lib/api'
import { queryKeys } from '../lib/catalog'
import { ticketsApi } from '../lib/tickets'

const PREPARING_POLL_MS = 3000

interface EmailViewerDialogProps {
  orderId: string
  open: boolean
  onClose: () => void
}

/** The confirmation email exactly as stored for the order: subject, recipient, body and the PDF attachment. */
export function EmailViewerDialog({ orderId, open, onClose }: EmailViewerDialogProps) {
  return (
    <Dialog open={open} onClose={onClose} title={t.emailViewer.title} size="wide">
      {open && <EmailBody orderId={orderId} />}
    </Dialog>
  )
}

const notStoredYet = (error: unknown) => error instanceof ApiError && error.status === 404

function EmailBody({ orderId }: { orderId: string }) {
  const email = useQuery({
    queryKey: queryKeys.orderEmail(orderId),
    queryFn: () => ticketsApi.orderEmail(orderId),
    // 404 means the body isn't stored yet (rendering is retried by the sender): ask again shortly.
    retry: (count, error) => !notStoredYet(error) && count < 2,
    refetchInterval: (query) => (notStoredYet(query.state.error) ? PREPARING_POLL_MS : false),
  })

  if (email.isPending) {
    return (
      <p role="status" className="text-ink-soft">
        {t.emailViewer.loading}
      </p>
    )
  }
  if (email.isError) {
    return notStoredYet(email.error) ? (
      <p role="status" className="text-ink-soft">
        {t.emailViewer.preparing}
      </p>
    ) : (
      <p role="alert" className="alert">
        {t.emailViewer.loadError(email.error.message)}
      </p>
    )
  }

  const data = email.data
  return (
    <div>
      {data.status === 'NotSent' && (
        <p className="mb-4 rounded border-l-4 border-ticket bg-paper-2 px-3 py-2 text-sm">{t.emailViewer.notSent}</p>
      )}
      <dl className="grid grid-cols-[auto_1fr] gap-x-4 gap-y-1 text-sm">
        <dt className="text-ink-soft">{t.emailViewer.to}</dt>
        <dd className="font-medium break-all">{data.to}</dd>
        <dt className="text-ink-soft">{t.emailViewer.subject}</dt>
        <dd className="font-medium break-words">{data.subject}</dd>
        <dt className="self-center text-ink-soft">{t.emailViewer.attachment}</dt>
        <dd>
          <PdfDownloadButton orderId={orderId} className="font-medium text-ink underline underline-offset-2">
            {data.attachmentName}
          </PdfDownloadButton>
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
