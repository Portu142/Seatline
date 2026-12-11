import { useMutation, useQueryClient } from '@tanstack/react-query'
import { useState } from 'react'
import { locale, t } from '../i18n'
import { queryKeys } from '../lib/catalog'
import { humanError } from '../lib/errors'
import { cancelRefusal, purchaseApi, type Order } from '../lib/purchase'
import { refundPreview, refundedTotal } from '../lib/refunds'
import { Dialog } from './Dialog'

const euro = new Intl.NumberFormat(locale, { style: 'currency', currency: 'EUR' })

const seatOrder = (a: { row: string; number: number }, b: { row: string; number: number }) =>
  a.row.length - b.row.length || a.row.localeCompare(b.row) || a.number - b.number

interface CancelOrderDialogProps {
  order: Order
  open: boolean
  onClose: () => void
  /** Called once the cancel went through, before the dialog closes. */
  onCancelled?: () => void
}

/**
 * Asks which seats to cancel (all of the still valid ones are ticked) and for confirmation; a refusal is explained
 * in place. Each opening starts afresh: the seats are the order's current Valid ones, all ticked.
 */
export function CancelOrderDialog({ order, open, onClose, onCancelled }: CancelOrderDialogProps) {
  if (!open) return null
  return <OpenCancelDialog order={order} onClose={onClose} onCancelled={onCancelled} />
}

function OpenCancelDialog({ order, onClose, onCancelled }: Omit<CancelOrderDialogProps, 'open'>) {
  const queryClient = useQueryClient()
  const [error, setError] = useState<string | null>(null)

  // An older API sends no tickets: the whole purchase is cancelled, with no body.
  const tickets = order.tickets
  const valid = (tickets ?? []).filter((ticket) => ticket.status === 'Valid').sort(seatOrder)
  const [selected, setSelected] = useState<ReadonlySet<string>>(() => new Set(valid.map((ticket) => ticket.id)))

  const refund = tickets
    ? refundPreview({ amount: order.amount, refunded: refundedTotal(order.refunds), tickets }, selected)
    : order.amount
  // The ticked seats that are still Valid: a refetch may have cancelled some while the dialog was open.
  const chosen = valid.filter((ticket) => selected.has(ticket.id))
  // An empty list means "every seat" to the API: with nothing chosen there is nothing to send.
  const nothingChosen = tickets !== undefined && chosen.length === 0

  const cancel = useMutation({
    mutationFn: async () => {
      if (nothingChosen) throw new Error('No seat chosen')
      return purchaseApi.cancelOrder(order.id, tickets ? chosen.map((ticket) => ticket.id) : undefined)
    },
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

  const toggle = (id: string) =>
    setSelected((current) => {
      const next = new Set(current)
      if (!next.delete(id)) next.add(id)
      return next
    })

  return (
    <Dialog open onClose={close} title={t.order.cancelDialog.title} locked={cancel.isPending}>
      {tickets ? (
        <fieldset className="border-0 p-0" disabled={cancel.isPending}>
          <legend className="font-medium">{t.order.cancelDialog.legend}</legend>
          <ul className="mt-2 space-y-1">
            {valid.map((ticket) => (
              <li key={ticket.id}>
                <label className="flex items-center gap-2">
                  <input type="checkbox" checked={selected.has(ticket.id)} onChange={() => toggle(ticket.id)} />
                  {t.order.cancelDialog.seatOption(
                    t.screening.seatName(ticket.row, ticket.number),
                    euro.format(ticket.price),
                  )}
                </label>
              </li>
            ))}
          </ul>
        </fieldset>
      ) : (
        <p className="text-ink-soft">
          {[...order.seats]
            .sort(seatOrder)
            .map((seat) => t.screening.seatName(seat.row, seat.number))
            .join(', ')}
        </p>
      )}
      <p role="status" className="mt-4 font-medium">
        {t.order.cancelDialog.refund(euro.format(refund))}
      </p>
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
        <button
          type="button"
          onClick={() => cancel.mutate()}
          disabled={cancel.isPending || nothingChosen}
          className="btn-primary"
        >
          {cancel.isPending ? t.order.cancelDialog.working : t.order.cancelDialog.confirm}
        </button>
      </div>
    </Dialog>
  )
}
