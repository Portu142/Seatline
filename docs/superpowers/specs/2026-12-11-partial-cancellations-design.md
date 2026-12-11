# Block 8 addition: cancelling some seats of a purchase (partial refunds) — design

Date: 2026-12-11 · Status: draft for approval · Branch `feat/block-8-cancellations-refunds` (not merged yet)
Builds on `2026-12-10-block-8-cancellations-refunds-design.md` and `2026-12-11-box-office-order-cancel-design.md`.

## Intent

When a purchase has several seats, the person cancelling chooses which seats to cancel ("two of us bought J14 and J15;
J15 can't come"). Only those seats are refunded and go back on sale; the rest stay valid. Both the customer (own
order, until 2 h before) and the box office (any order, until the start) can do it. Cancelling every remaining seat is
the old whole-order cancel.

## Goals

- Customer "Cancel purchase" dialog and box office "Cancel" dialog list the order's still-valid seats as checkboxes,
  all ticked by default; the person unticks what they keep. The refund shown updates with the selection. Zero ticked
  disables the confirm button.
- A cancel may be repeated later on the remaining seats. When the last valid seat is cancelled the order becomes
  Refunded (coupon use freed, as today).
- Refund per seat = that ticket's `PaidPrice` (the coupon discount is already spread across seats; Σ PaidPrice = order
  Amount). The refund that cancels the last valid seat refunds `Amount − Σ earlier refunds` so rounding never leaves a
  cent behind.
- Every refund is a row in a new **refund record** (`Refund`): order, tickets, amount, reason, status
  (Pending → Refunded), idempotency key, created/completed times. The gateway refunds that amount with that key. The
  sweeper resumes Pending records. This is also the history block 10 will chart.
- One path for every cancel: customer, box office, screening cancel and "no email, no charge" all become "cancel these
  tickets" (the last two always select every remaining valid ticket — screening cancel also Used ones, as today).
- The cancellation email lists only the seats cancelled this time and this refund's amount, and when seats remain it
  says en "Your other seats are still valid." / es "Tus otras butacas siguen siendo válidas.".
- Order page: remaining tickets as today; cancelled tickets shown struck through with "Cancelled"; a "Refunds" list
  (date, seats, amount, "refunding…" while Pending). Box office Purchases tab: seats per row show their state; the
  dialog lists valid seats.
- Sales keep counting only non-cancelled tickets of Paid orders (already true), so a partial cancel lowers sales by
  exactly the cancelled seats.

## Rules

- Which tickets may be selected: tickets of this order that are **Valid**. A selected ticket that is Used →
  `ticket_used`; already Cancelled → `already_cancelled`; not in the order → 400. Other tickets of the order being Used
  does not block cancelling the valid ones (box office: three friends went in, the fourth didn't come).
- Customer: until 2 h before the start (`too_late`), not if the screening is Cancelled (`screening_cancelled`), not
  while the confirmation is in flight (`confirming`), only own order (404 otherwise).
- Box office: until the start (`screening_started`), not Cancelled, not while the confirmation is in flight.
- The order stays **Paid** while it has at least one Valid or Used ticket. When the cancel leaves none, the order goes
  Refunding (or straight to Refunded once its last refund record completes) with the cancel's reason, exactly like
  today's whole-order cancel.
- Concurrency: everything that changes tickets of an order runs under the order row lock (lock order unchanged: order
  row → HoldPayment advisory → after commit, reservation locks on their own connection; no gateway call under a
  lock). Two partial cancels of the same order serialize; the second re-reads ticket states under the lock. A door scan
  racing the cancel keeps today's "update Valid tickets, then check" pattern, per selected ticket.
- Seats go back on sale only for the cancelled tickets' seats (not the whole hold), only for reasons that release
  seats today (customer, box office, undeliverable), never for screening cancels, and never while another Paid order of
  the same hold has a live ticket for that seat (the duplicate-payment case).
- Idempotency: each refund record has its own key `refund-{refundId}`. Migration backfills one record per existing
  Refunding/Refunded order with the key it already used (`refund-{orderId}`) so a retry never refunds twice.

## API

- Customer: `POST /api/orders/{id}/cancel` takes an optional body `{ "ticketIds": [...] }`. No body or empty list =
  every remaining valid ticket (backward compatible). 200 returns the updated order; 409 "Order cannot be
  cancelled." + `reason`; 400 for unknown ticket ids.
- Box office: `POST /api/admin/orders/{id}/cancel` takes the same optional body.
- `OrderDto` gains each ticket's id/status (if not already there) and `refunds: [{ id, createdAt, amount, status,
  seats: [{row, number}] }]`. `AdminOrderDto` gains `tickets: [{ id, row, number, status, paidPrice }]` and keeps
  `cancellable` = "at least one valid ticket can be cancelled now".
- `IPaymentGateway.RefundAsync(paymentId, amount, idempotencyKey, ct)` — Stripe sends the amount in cents; the
  simulated gateway records it.

## Email outbox

The unique index `(OrderId, Kind)` becomes `(OrderId, Kind, RefundId)` with a nullable `RefundId` on outgoing emails
(Cancellation rows carry their refund record; Confirmation rows have none). Each cancel queues one Cancellation row.

## Non-goals

Changing a seat for another (exchanges), re-sending updated ticket PDFs after a partial cancel (the cancelled QR codes
are already rejected at the door), refunding a custom amount, partial refunds for counter sales (block 9), refunds
charts (block 10).

## Approaches considered

1. **Refund records** — chosen by Portu: one row per refund, order stays Paid while seats remain; clean history,
   safe resume, one path for all cancels.
2. Split the order into a new order for the cancelled seats — rejected: two orders sharing one payment confuse
   refunds, sales, emails and My tickets.
3. A running "refunded amount" on the order — rejected: no per-refund record, unsafe to resume.

## Left to the builder

Table and column names, migration details (including the backfill), how the dialogs lay out the checkboxes, test
names, where shared rules live.

## Decisions settled after the builder check (designer's calls)

1. **Used tickets and when an order closes.** A ticket is *refunded* when it belongs to a refund record. Customer and
   box office cancels only take Valid tickets and set them Cancelled. A screening cancel takes every ticket not yet
   refunded: Valid ones become Cancelled, Used ones stay Used (the door history is true) but join that refund record.
   The order closes (Refunding → Refunded, coupon freed, order `RefundReason` set) when no ticket remains outside a
   refund record. "No email, no charge" keeps today's rule: refused if any ticket is Used, otherwise it takes every
   ticket.
2. **Payment-time refunds** (`duplicate_payment`, `seats_taken`, `screening_started`, `screening_cancelled` decided
   at payment) also create a refund record, with no tickets and the whole `Amount`. One refund mechanism; the order
   page lists them like any other refund (with no seats).
3. **Where the reason lives.** Each refund record has its own reason; that is the source of truth for seat release,
   the sweeper and the cancellation email. The order keeps `RefundReason` = the reason of the refund that closed it
   (the order page's closed-order text, sales and coupon queries keep working as today). While the order is Paid the
   order page shows each refund with its own reason text.
4. **A new cancel while an earlier refund is Pending** is allowed. The remainder rule counts every refund record
   (Pending and Refunded). Each record is sent to the gateway on its own with its own key; their sum never exceeds the
   payment. The order page shows the Pending one as "refunding…".
5. **Coupon and visible order status** stay driven by the order status as today: the coupon use is freed when the
   order reaches Refunded; a partially refunded order is `Paid`.
6. **Seat release and the sweeper.** The sweeper finds, per refund record whose reason releases seats, the cancelled
   tickets whose seat reservation in the hold is still Sold, and releases just those seats (unless another Paid order
   of the hold has a live ticket for the seat, or the screening has started). `ReleaseSoldSeatsAsync` gains a seat
   filter.
7. The outbox unique index on `(OrderId, Kind, RefundId)` must treat NULL as equal for Confirmation rows (Postgres
   `NULLS NOT DISTINCT`, or a partial index per kind).
