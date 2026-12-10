import { useMutation, useQueryClient } from '@tanstack/react-query'
import { useState } from 'react'
import { locale, t } from '../i18n'
import { queryKeys } from '../lib/catalog'
import { humanError } from '../lib/errors'
import { cancelRefusal, purchaseApi, type Order } from '../lib/purchase'
import { Dialog } from './Dialog'

const euro = new Intl.NumberFormat(locale, { style: 'currency', currency: 'EUR' })

interface CancelOrderDialogProps {
  order: Order
  /** Seat names in seat order, already formatted. */
  seats: string[]
  open: boolean
  onClose: () => void
  /** Called once the cancel went through, before the dialog closes. */
  onCancelled?: () => void
}

/** Asks for confirmation before cancelling a paid order; a refusal is explained in place. */
export function CancelOrderDialog({ order, seats, open, onClose, onCancelled }: CancelOrderDialogProps) {
  const queryClient = useQueryClient()
  const [error, setError] = useState<string | null>(null)

  const cancel = useMutation({
    mutationFn: () => purchaseApi.cancelOrder(order.id),
    onSuccess: (updated) => {
      queryClient.setQueryData(queryKeys.order(order.id), updated)
      void queryClient.invalidateQueries({ queryKey: queryKeys.tickets })
      onCancelled?.()
      onClose()
    },
    onError: (failure) => {
      const refusal = cancelRefusal(failure)
      setError(refusal ? t.order.cancelRefusals[refusal] : humanError(failure))
      // The order changed under the page (used ticket, cancelled screening...): show its real state.
      if (refusal) void queryClient.invalidateQueries({ queryKey: queryKeys.order(order.id) })
    },
  })

  const close = () => {
    setError(null)
    cancel.reset()
    onClose()
  }

  return (
    <Dialog open={open} onClose={close} title={t.order.cancelDialog.title} locked={cancel.isPending}>
      <p className="font-medium">{t.order.cancelDialog.refund(euro.format(order.amount))}</p>
      <p className="mt-2 text-ink-soft">{seats.join(', ')}</p>
      <p className="mt-2 text-ink-soft">{t.order.cancelDialog.warning}</p>
      {error && (
        <p role="alert" className="alert mt-4">
          {error}
        </p>
      )}
      <div className="mt-6 flex justify-end gap-3">
        <button type="button" onClick={close} disabled={cancel.isPending} className="btn-secondary">
          {t.order.cancelDialog.keep}
        </button>
        <button type="button" onClick={() => cancel.mutate()} disabled={cancel.isPending} className="btn-primary">
          {cancel.isPending ? t.order.cancelDialog.working : t.order.cancelDialog.confirm}
        </button>
      </div>
    </Dialog>
  )
}
