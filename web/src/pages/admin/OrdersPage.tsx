import { useMutation, useQuery, useQueryClient } from '@tanstack/react-query'
import { useEffect, useRef, useState, type SyntheticEvent } from 'react'
import { useSearchParams } from 'react-router'
import { Dialog } from '../../components/Dialog'
import { ListSkeleton } from '../../components/ListSkeleton'
import { LoadError } from '../../components/LoadError'
import { t } from '../../i18n'
import {
  adminCancelRefusal,
  adminOrderQueryKeys,
  adminOrdersApi,
  type AdminOrder,
  type AdminOrderSearch,
  type AdminOrderTicket,
} from '../../lib/adminOrders'
import { formatShortDate, formatTime } from '../../lib/dates'
import { clientErrorMessage, humanError, isClientError } from '../../lib/errors'
import { hallName } from '../../lib/hallNames'
import { refundPreview } from '../../lib/refunds'
import { formatEuro } from '../../lib/sales'

const seatOrder = (a: { row: string; number: number }, b: { row: string; number: number }) =>
  a.row.length - b.row.length || a.row.localeCompare(b.row) || a.number - b.number

/** The seats a cancel could still take: the Valid ones (cancelled and used seats are not named on the button). */
const validSeatNames = (order: AdminOrder) =>
  order.tickets
    .filter((ticket) => ticket.status === 'Valid')
    .sort(seatOrder)
    .map((ticket) => t.screening.seatName(ticket.row, ticket.number))
    .join(', ')

const channelLabel = (order: AdminOrder) =>
  order.channel === 'online'
    ? t.adminOrders.channel.online
    : order.paymentMethod === 'card'
      ? t.adminOrders.channel.counterCard
      : t.adminOrders.channel.counterCash

const cents = (amount: number) => Math.round(amount * 100)

/** The order's seats with their state: a used one says so, a cancelled one is struck through. */
function SeatLine({ tickets }: { tickets: AdminOrderTicket[] }) {
  return tickets.map((ticket, index) => {
    const seat = t.screening.seatName(ticket.row, ticket.number)
    return (
      <span key={ticket.id}>
        {index > 0 && ', '}
        {ticket.status === 'Valid' ? (
          seat
        ) : (
          <span className={ticket.status === 'Cancelled' ? 'line-through' : undefined}>
            {t.adminOrders.seatState(seat, t.tickets.status[ticket.status])}
          </span>
        )}
      </span>
    )
  })
}

interface CancelSeatsProps {
  order: AdminOrder
  email: string
  pending: boolean
  onConfirm: (ticketIds: string[]) => void
  onClose: () => void
}

/** The dialog's content: the order's Valid seats, all ticked, and what cancelling the ticked ones refunds. */
function CancelSeats({ order, email, pending, onConfirm, onClose }: CancelSeatsProps) {
  const valid = order.tickets.filter((ticket) => ticket.status === 'Valid').sort(seatOrder)
  const [selected, setSelected] = useState<ReadonlySet<string>>(() => new Set(valid.map((ticket) => ticket.id)))
  // The ticked seats that are still Valid: a refetch may have cancelled some while the dialog was open.
  const chosen = valid.filter((ticket) => selected.has(ticket.id))
  const refund = refundPreview(
    {
      amount: order.total,
      refunded: order.refundedAmount,
      tickets: order.tickets.map((ticket) => ({ ...ticket, price: ticket.paidPrice })),
    },
    selected,
  )
  const chosenSeats = chosen.map((ticket) => t.screening.seatName(ticket.row, ticket.number)).join(', ')
  const toggle = (id: string) =>
    setSelected((current) => {
      const next = new Set(current)
      if (!next.delete(id)) next.add(id)
      return next
    })

  return (
    <>
      <fieldset className="border-0 p-0" disabled={pending}>
        <legend className="font-medium">{t.adminOrders.legend}</legend>
        <ul className="mt-2 space-y-1">
          {valid.map((ticket) => (
            <li key={ticket.id}>
              <label className="flex items-center gap-2">
                <input type="checkbox" checked={selected.has(ticket.id)} onChange={() => toggle(ticket.id)} />
                {t.adminOrders.seatOption(
                  t.screening.seatName(ticket.row, ticket.number),
                  formatEuro(ticket.paidPrice),
                )}
              </label>
            </li>
          ))}
        </ul>
      </fieldset>
      {order.channel === 'counter' ? (
        <>
          <p className="mt-4 font-medium">{t.adminOrders.counterConfirm(order.code, chosenSeats)}</p>
          <p className="mt-2 font-medium">{t.adminOrders.giveBack(formatEuro(refund))}</p>
        </>
      ) : (
        <p className="mt-4 font-medium">{t.adminOrders.confirm(email, formatEuro(refund), chosenSeats)}</p>
      )}
      <p className="mt-2 text-ink-soft">{t.adminOrders.warning}</p>
      <div className="mt-6 flex justify-end gap-3">
        <button type="button" onClick={onClose} disabled={pending} className="btn-secondary">
          {t.adminOrders.keep}
        </button>
        <button
          type="button"
          onClick={() => onConfirm(chosen.map((ticket) => ticket.id))}
          // An empty list means "every seat" to the API: with nothing chosen there is nothing to send.
          disabled={pending || chosen.length === 0}
          className="btn-primary"
        >
          {pending ? t.adminOrders.working : t.adminOrders.confirmAction}
        </button>
      </div>
    </>
  )
}

/** Box office lookup of a customer's purchases by email, with a full-refund cancel while the screening has not started. */
export function OrdersPage() {
  const queryClient = useQueryClient()
  // `?code=` (from a link in the Activity tab) opens with that code already searched.
  const [params] = useSearchParams()
  const linkedCode = params.get('code')?.trim() ?? ''
  const [mode, setMode] = useState<'email' | 'code'>(linkedCode ? 'code' : 'email')
  const [typed, setTyped] = useState(linkedCode)
  const [lookup, setLookup] = useState<{ mode: 'email' | 'code'; value: string } | null>(
    linkedCode ? { mode: 'code', value: linkedCode } : null,
  )
  const email = lookup?.mode === 'email' ? lookup.value : null
  const [targetId, setTargetId] = useState<string | null>(null)
  const [actionError, setActionError] = useState<string | null>(null)
  const [cancelled, setCancelled] = useState<string | null>(null)
  const cancelledRef = useRef<HTMLParagraphElement>(null)

  const searchKey =
    lookup?.mode === 'code' ? adminOrderQueryKeys.code(lookup.value) : adminOrderQueryKeys.search(email ?? '')
  const search = useQuery({
    queryKey: searchKey,
    queryFn: () =>
      lookup!.mode === 'code' ? adminOrdersApi.searchByCode(lookup!.value) : adminOrdersApi.search(email!),
    enabled: lookup !== null,
  })

  const cancel = useMutation({
    mutationFn: async ({ order, ticketIds }: { order: AdminOrder; ticketIds: string[] }) => {
      if (ticketIds.length === 0) throw new Error('No seat chosen')
      return adminOrdersApi.cancel(order.id, ticketIds)
    },
    onSuccess: (updated, { order }) => {
      // The row changes in place: no second request, and the button goes with its `cancellable`.
      queryClient.setQueryData<AdminOrderSearch>(
        searchKey,
        (current) =>
          current && { ...current, orders: current.orders.map((order) => (order.id === updated.id ? updated : order)) },
      )
      setTargetId(null)
      // What this cancel refunded; the order stays Paid while some of its seats are still valid.
      const refunded = formatEuro((cents(updated.refundedAmount) - cents(order.refundedAmount)) / 100)
      setCancelled(
        order.channel === 'counter'
          ? t.adminOrders.counterSeatsCancelled(refunded, order.paymentMethod ?? 'cash')
          : updated.status === 'Paid'
            ? t.adminOrders.seatsCancelled(refunded)
            : t.adminOrders.cancelled(refunded),
      )
    },
    onError: (failure) => {
      const refusal = adminCancelRefusal(failure)
      setActionError(
        refusal
          ? t.adminOrders.refusals[refusal]
          : isClientError(failure)
            ? clientErrorMessage(failure)
            : humanError(failure),
      )
      setTargetId(null)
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
    if (lookup && value === lookup.value && mode === lookup.mode) void search.refetch()
    else setLookup({ mode, value })
  }

  const orders = search.data?.orders ?? []
  // The live order, so a refetch while the dialog is open shows its current seats.
  const target = orders.find((order) => order.id === targetId) ?? null

  return (
    <section aria-labelledby="orders-heading">
      <h2 id="orders-heading" className="font-display text-4xl">
        {t.admin.orders}
      </h2>

      <form onSubmit={onSearch} className="mt-4 flex flex-wrap items-end gap-3">
        <div>
          <label htmlFor="orders-mode" className="block text-sm font-medium">
            {t.adminOrders.searchBy}
          </label>
          <select
            id="orders-mode"
            value={mode}
            onChange={(event) => setMode(event.target.value === 'code' ? 'code' : 'email')}
            className="field h-12"
          >
            <option value="email">{t.adminOrders.byEmail}</option>
            <option value="code">{t.adminOrders.byCode}</option>
          </select>
        </div>
        <div className="min-w-0 grow sm:max-w-md">
          <label htmlFor="orders-query" className="block text-sm font-medium">
            {mode === 'code' ? t.adminOrders.codeLabel : t.adminOrders.searchLabel}
          </label>
          <input
            id="orders-query"
            type={mode === 'code' ? 'text' : 'email'}
            value={typed}
            onChange={(event) => setTyped(event.target.value)}
            autoComplete="off"
            className="field h-12"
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
          {cancelled}
        </p>
      )}

      {search.isPending && search.isFetching && <ListSkeleton label={t.adminOrders.loading} />}
      {search.isError && (
        <LoadError className="mt-6 text-alert" error={search.error} onRetry={() => void search.refetch()} />
      )}
      {!lookup && <p className="mt-6 text-ink-soft">{t.adminOrders.start}</p>}
      {search.data && orders.length === 0 && (
        <p className="mt-6 text-ink-soft">{lookup?.mode === 'code' ? t.adminOrders.emptyCode : t.adminOrders.empty}</p>
      )}
      {search.data?.customer && orders.length > 0 && (
        <p className="mt-6 text-ink-soft">
          {t.adminOrders.customer(search.data.customer.name, search.data.customer.email)}
        </p>
      )}
      {orders.length > 0 && (
        <ul className="mt-3 divide-y divide-rule border-y border-rule" aria-label={t.adminOrders.caption}>
          {orders.map((order) => (
            <li key={order.id} className="flex flex-wrap items-center justify-between gap-3 py-3">
              <div className="min-w-0">
                <p className="font-medium text-ink">{order.movieTitle}</p>
                <p className="text-sm text-ink-soft">
                  {formatShortDate(order.startsAt)} · {formatTime(order.startsAt)} · {hallName(order.auditorium)}
                </p>
                <p className="text-sm text-ink-soft">
                  {t.adminOrders.code(order.code)} · {channelLabel(order)}
                  {order.email && ` · ${order.email}`}
                </p>
                <p className="text-sm text-ink-soft">
                  <SeatLine tickets={order.tickets} /> · {formatEuro(order.total)} ·{' '}
                  {t.adminOrders.status[order.status] ?? order.status}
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
                    setTargetId(order.id)
                  }}
                  aria-label={t.adminOrders.cancelLabel(order.movieTitle, validSeatNames(order))}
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
        onClose={() => setTargetId(null)}
        title={t.adminOrders.dialogTitle}
        locked={cancel.isPending}
      >
        {target && (
          <CancelSeats
            key={target.id}
            order={target}
            email={search.data?.customer?.email ?? target.email ?? ''}
            pending={cancel.isPending}
            onConfirm={(ticketIds) => cancel.mutate({ order: target, ticketIds })}
            onClose={() => setTargetId(null)}
          />
        )}
      </Dialog>
    </section>
  )
}
