import { useMutation, useQuery, useQueryClient } from '@tanstack/react-query'
import { useEffect, useRef, useState, type SyntheticEvent } from 'react'
import { Dialog } from '../../components/Dialog'
import { LoadError } from '../../components/LoadError'
import { t } from '../../i18n'
import {
  adminCancelRefusal,
  adminOrderQueryKeys,
  adminOrdersApi,
  type AdminOrder,
  type AdminOrderSearch,
} from '../../lib/adminOrders'
import { formatShortDate, formatTime } from '../../lib/dates'
import { clientErrorMessage, humanError, isClientError } from '../../lib/errors'
import { formatEuro } from '../../lib/sales'

const seatNames = (order: AdminOrder) => order.seats.map((seat) => t.screening.seatName(seat.row, seat.number)).join(', ')

/** Box office lookup of a customer's purchases by email, with a full-refund cancel while the screening has not started. */
export function OrdersPage() {
  const queryClient = useQueryClient()
  const [typed, setTyped] = useState('')
  const [email, setEmail] = useState<string | null>(null)
  const [target, setTarget] = useState<AdminOrder | null>(null)
  const [actionError, setActionError] = useState<string | null>(null)
  const [cancelled, setCancelled] = useState<AdminOrder | null>(null)
  const cancelledRef = useRef<HTMLParagraphElement>(null)

  const searchKey = adminOrderQueryKeys.search(email ?? '')
  const search = useQuery({
    queryKey: searchKey,
    queryFn: () => adminOrdersApi.search(email!),
    enabled: email !== null,
  })

  const cancel = useMutation({
    mutationFn: (order: AdminOrder) => adminOrdersApi.cancel(order.id),
    onSuccess: (updated) => {
      // The row changes in place: no second request, and the button goes with its `cancellable`.
      queryClient.setQueryData<AdminOrderSearch>(searchKey, (current) =>
        current && { ...current, orders: current.orders.map((order) => (order.id === updated.id ? updated : order)) },
      )
      setTarget(null)
      setCancelled(updated)
    },
    onError: (failure) => {
      const refusal = adminCancelRefusal(failure)
      setActionError(
        refusal ? t.adminOrders.refusals[refusal] : isClientError(failure) ? clientErrorMessage(failure) : humanError(failure),
      )
      setTarget(null)
      setCancelled(null)
      // The order changed under the page: show its real state.
      void queryClient.invalidateQueries({ queryKey: searchKey })
    },
  })

  // The Cancel button leaves with the order, so focus moves to the confirmation.
  useEffect(() => {
    if (cancelled) cancelledRef.current?.focus()
  }, [cancelled])

  const onSearch = (event: SyntheticEvent) => {
    event.preventDefault()
    const value = typed.trim()
    if (value === '') return
    setActionError(null)
    setCancelled(null)
    if (value === email) void search.refetch()
    else setEmail(value)
  }

  const orders = search.data?.orders ?? []

  return (
    <section aria-labelledby="orders-heading">
      <h2 id="orders-heading" className="font-display text-4xl">
        {t.admin.orders}
      </h2>

      <form onSubmit={onSearch} className="mt-4 flex flex-wrap items-end gap-3">
        <div className="min-w-0 grow sm:max-w-md">
          <label htmlFor="orders-email" className="block text-sm font-medium">
            {t.adminOrders.searchLabel}
          </label>
          <input
            id="orders-email"
            type="email"
            value={typed}
            onChange={(event) => setTyped(event.target.value)}
            autoComplete="off"
            className="mt-1 w-full rounded-md border border-rule bg-paper px-3 py-2"
          />
        </div>
        <button type="submit" disabled={search.isFetching} className="btn-primary">
          {search.isFetching ? t.adminOrders.searching : t.adminOrders.search}
        </button>
      </form>

      {actionError && (
        <p role="alert" className="mt-4 alert">
          {actionError}
        </p>
      )}

      {cancelled && (
        <p ref={cancelledRef} role="status" tabIndex={-1} className="mt-4 alert">
          {t.adminOrders.cancelled(formatEuro(cancelled.total))}
        </p>
      )}

      {search.isPending && search.isFetching && (
        <p role="status" className="mt-6 text-ink-soft">
          {t.adminOrders.loading}
        </p>
      )}
      {search.isError && (
        <LoadError className="mt-6 text-alert" error={search.error} onRetry={() => void search.refetch()} />
      )}
      {search.data && orders.length === 0 && <p className="mt-6 text-ink-soft">{t.adminOrders.empty}</p>}
      {search.data?.customer && orders.length > 0 && (
        <p className="mt-6 text-ink-soft">{t.adminOrders.customer(search.data.customer.name, search.data.customer.email)}</p>
      )}
      {orders.length > 0 && (
        <ul className="mt-3 divide-y divide-rule border-y border-rule" aria-label={t.adminOrders.caption}>
          {orders.map((order) => (
            <li key={order.id} className="flex flex-wrap items-center justify-between gap-3 py-3">
              <div className="min-w-0">
                <p className="font-medium text-ink">{order.movieTitle}</p>
                <p className="text-sm text-ink-soft">
                  {formatShortDate(order.startsAt)} · {formatTime(order.startsAt)} · {t.screeningForm.hallName(order.auditorium)}
                </p>
                <p className="text-sm text-ink-soft">
                  {seatNames(order)} · {formatEuro(order.total)} · {t.adminOrders.status[order.status] ?? order.status}
                </p>
                {!order.cancellable && order.notCancellableReason && order.notCancellableReason !== 'not_paid' && (
                  <p className="text-sm text-ink-soft">{t.adminOrders.refusals[order.notCancellableReason]}</p>
                )}
              </div>
              {order.cancellable && (
                <button
                  type="button"
                  onClick={() => {
                    setActionError(null)
                    setCancelled(null)
                    setTarget(order)
                  }}
                  aria-label={t.adminOrders.cancelLabel(order.movieTitle, seatNames(order))}
                  className="rounded-md px-2 py-1 text-sm font-medium text-alert hover:text-ink"
                >
                  {t.adminOrders.cancelAction}
                </button>
              )}
            </li>
          ))}
        </ul>
      )}

      <Dialog
        open={target !== null}
        onClose={() => setTarget(null)}
        title={t.adminOrders.dialogTitle}
        locked={cancel.isPending}
      >
        {target && (
          <>
            <p className="font-medium">
              {t.adminOrders.confirm(search.data?.customer?.email ?? email ?? '', formatEuro(target.total), seatNames(target))}
            </p>
            <p className="mt-2 text-ink-soft">{t.adminOrders.warning}</p>
            <div className="mt-6 flex justify-end gap-3">
              <button type="button" onClick={() => setTarget(null)} disabled={cancel.isPending} className="btn-secondary">
                {t.adminOrders.keep}
              </button>
              <button type="button" onClick={() => cancel.mutate(target)} disabled={cancel.isPending} className="btn-primary">
                {cancel.isPending ? t.adminOrders.working : t.adminOrders.confirmAction}
              </button>
            </div>
          </>
        )}
      </Dialog>
    </section>
  )
}
