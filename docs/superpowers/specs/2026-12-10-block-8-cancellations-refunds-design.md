# Block 8 — Customer cancellations and refunds: design

Date: 2026-12-10 · Status: draft for approval · Phase 2, block 8 of 4 (7 types/coupons done; 9 counter sales; 10 admin panel)

## Intent

Today a customer who bought tickets cannot cancel them ("No se pueden cancelar entradas", deferred to phase 2), and the
box office cannot cancel a screening once anything is sold (409 "Screening has sold seats."). Real cinemas allow both.
This block lets a customer cancel a whole purchase and get the money back, and lets the box office cancel a screening
with sales, refunding every buyer. It must keep the project's showcase qualities: no money lost or double refunded, a
crash at any point finished by the sweeper, used tickets never refunded by a customer, and everything in English and
Spanish.

## Goals

- A customer cancels a whole Paid order of theirs until **2 hours before the screening starts** and gets **everything
  they paid** back (no fee). Seats go back on sale. The coupon use is released (already true for Refunded orders).
- The box office cancels a screening that has sales: the screening stops selling at once, every Paid order of it is
  cancelled and refunded in full.
- Both send the customer a short cancellation email ("purchase cancelled, €X refunded") in the order's language.
- Door, My tickets, order page, sales and occupancy reflect it.

## Non-goals

- Cancelling single tickets of an order (Portu chose whole order).
- Fees, partial refunds, store credit, exchanges to another screening.
- Admin refunding one arbitrary order (not asked; block 10 may add order tools).
- Real Stripe account changes: Stripe stays as built (test mode / simulated gateway).

## Anti-goals (failure even if it "works")

- A ticket that is refunded can still enter at the door, or a used ticket is refunded by a customer cancellation.
- A refund paid twice, or an order stuck in Refunding forever.
- The cancellation email failing triggers "no email, no charge" logic, or a confirmation email is sent after the order
  was cancelled.

## Approaches considered

1. **Generalize the existing "no email, no charge" path (chosen).** That path already cancels a Paid order safely:
   under the order row and hold-payment locks it cancels Valid tickets and sets the order Refunding (rolls back if any
   ticket is Used), commits, releases the seats unless the screening started, then runs the existing two-phase refund
   (Refunding committed → gateway call with no lock and a stable idempotency key → Refunded), with the sweeper resuming
   anything unfinished. Block 8 turns it into one "cancel a paid order with reason X" operation used by three callers.
2. Refund first, cancel after — rejected: between the two a refunded ticket could still be scanned in.
3. A cancellation-request queue processed later — rejected: an extra state and a delay for no gain; refunds already
   resume on their own.

## Behaviour

### Customer cancels an order

- Endpoint `POST /api/orders/{id}/cancel` (signed in, owner only — someone else's order is 404 like `GET`).
  Rate limited per user (the existing holds policy is fine). Returns the updated `OrderDto` (status `Refunding` or
  `Refunded`).
- Allowed only when all hold:
  - the order is `Paid`;
  - its confirmation email is `Sent` or `NotSent` — while it is `Pending` (or `Failed` and waiting for the
    undeliverable sweep) the order may still be cancelled by "no email, no charge", and a confirmation must never go
    out after a cancellation; both cases are refused with `confirming` (**my call**);
  - now ≤ screening start − cancellation window (default 2 h, setting `Cancellations:Window`, a `TimeSpan`);
  - the screening is not Cancelled (then the box office refund handles it);
  - no ticket of the order is `Used`.
- Refusal: 409 with title `"Order cannot be cancelled."` and extension `reason` ∈ `not_paid`, `confirming`, `too_late`,
  `ticket_used`, `screening_cancelled`. The web translates the reason; the server sentence is never shown.
- Effect: tickets `Cancelled`, order `Refunding` with `RefundReason = customer_cancelled`, seats released (back on sale,
  watchers notified, occupancy notified), cancellation email queued in the same transaction as the cancel, refund
  completed; the response comes after the refund attempt (usually `Refunded`; `Refunding` if the gateway call failed —
  the sweeper finishes it, and the order page already polls Refunding).
- Repeated or concurrent cancels are harmless: only the call that moves the order out of Paid does the rest; a second
  call on a Refunding/Refunded order returns 409 `not_paid`.
- `OrderDto` gains (add-only) `cancellableUntil` (`DateTimeOffset?`): the deadline when the order is Paid, its
  confirmation email is Sent/NotSent and the screening is not cancelled, else null — so the button only appears when a
  cancel can succeed (it shows up seconds after payment, once the email is out; the order page already polls).

### Box office cancels a screening with sales

- **Only before the screening starts (decided by Portu).** Once `StartsAt` has passed, cancel is refused with 409
  title `"Screening has started."` (problem extension `reason: screening_started`), whether or not anything was sold;
  the admin tab disables Cancel for started screenings and translates the refusal. The check runs inside the locked
  transaction, after the row lock.
- `POST /api/admin/screenings/{id}/cancel` no longer refuses with 409 when seats are sold. In its existing locked
  transaction it sets the screening Cancelled (holds dropped as today). The request returns as soon as that commits
  (the screening DTO shows Cancelled). The refunds run after the response, not tied to the request, the same way the
  existing code closes payment pages after a cancel: for each Paid order of the screening, one at a time and with no
  lock held across orders, the cancel operation with `RefundReason = screening_cancelled`. A new sweeper step in
  `OrderLifecycle` cancels any Paid order of a Cancelled screening that is still Paid, so a crash or a gateway outage
  mid-way is finished (**my call**).
- A Paid order of the cancelled screening whose confirmation email is still `Pending` (or `Failed` not yet swept): the
  cancel operation also closes that email row with a new final status `Withdrawn` ("the order was cancelled before it
  was sent"), so the sender never sends QR codes for cancelled tickets and a later failure can never reach the
  undeliverable handler (**my call**). The sender only sends `Pending` rows, so `Withdrawn` is never picked up.
- Seats are not released for a cancelled screening (nothing can be bought).
- Orders with a Used ticket (possible only because the door opens shortly before the start): **my call** — the
  screening will not take place, so these orders are refunded too; their Used tickets stay Used, the Valid ones become
  Cancelled. This is the one exception to "used tickets are never refunded", which keeps holding for customer
  cancellations and "no email, no charge".
- Pending orders keep today's behaviour (pages closed; a payment that completes anyway is refunded as screening
  cancelled — it already is).
- The admin screenings tab: the cancel confirmation, when the screening has sales, says how many orders and tickets
  will be refunded (data from the existing occupancy counts or a small count in the screenings list) — **my call**:
  the screening DTO gains `paidOrders` (add-only) for this message.

### Cancellation email

- New outbox kind. `OutgoingEmail` gains `Kind` (`Confirmation` | `Cancellation`, existing rows backfilled to
  Confirmation); the unique "one per order" becomes one per (order, kind).
- Content (order language): movie, hall, local start, the cancelled seats with type, amount refunded, the reason line
  ("You cancelled this purchase" / "The screening was cancelled by the cinema"), and that the refund goes back to the
  card used (simulated gateway: same text). No QR codes, no PDF.
- A cancellation email that ends `Failed` is only logged: it never triggers the undeliverable handler (that handler
  stays bound to the confirmation kind).
- Every existing reader of the outbox by order (`OrdersController.Email` viewer, the undeliverable sweep query on
  `Failed`, `TicketBackfill`, the sender's lease/retry) is filtered to the `Confirmation` kind; the in-app email viewer
  keeps showing the confirmation email (**my call**).

### What else changes

- **Order page:** for a Paid order with `cancellableUntil` in the future, a "Cancel purchase" button; it opens a confirm
  dialog: what will be refunded (amount), seats, "Seats go back on sale. This cannot be undone." Confirm → call →
  the page shows Refunding/Refunded with the reason. Past the deadline: a line "Cancellation closed (until …)" or
  nothing — **my call**: show "You can cancel until {date time}" while open and nothing afterwards.
- **My tickets:** cancelled tickets already stay with their status; each row links to its order (check, add if
  missing) so the customer finds the button.
- **Refund reasons on the web:** `customer_cancelled` ("You cancelled this purchase. We refunded your money.") and
  `screening_cancelled` ("The cinema cancelled this screening. We refunded your money."), both languages.
- **Door:** cancelled tickets already show "Not valid — cancelled". No change beyond tests.
- **Sales:** revenue counts non-cancelled tickets of Paid orders, so refunded orders already drop out; add a test.
  (A "refunds" figure belongs to the block 10 panel.)
- **Occupancy:** freed seats and counts already notify; covered by reusing the release code.
- **Demo data:** a few seeded Refunded orders with `customer_cancelled` so My tickets and sales show the case —
  **my call**, small.
- **README:** feature tour, purchase/refund section, roadmap, Next list.

## Concurrency and safety (the review focus)

- Cancel vs payment webhook for the same order: both take the order row lock; the cancel requires Paid, the webhook on
  a Paid order is a no-op — no double effect.
- Cancel vs door scan: the cancel only flips Valid tickets inside the order lock and rolls back if any is Used; the door
  validates with a single conditional update — whichever commits first wins; a ticket scanned first blocks the cancel
  (`ticket_used`), a cancel first makes the scan "Not valid — cancelled".
- Cancel vs confirmation email: refused while the email is Pending; the sender only sends Pending rows.
- Customer cancel vs box office screening cancel: both go through the same operation; the second finds the order not
  Paid and does nothing.
- Lock order stays as today's undeliverable path (order row lock → hold-payment lock); no new lock types.
- Every step after the cancel commit (release, email, refund) is resumable by the sweeper.

## Tests (minimum)

- Customer cancel happy path: tickets Cancelled, order Refunded with reason, seats bookable again, coupon use released,
  cancellation email queued once, gateway refund called once with the order's key.
- Each refusal reason, including the 2 h boundary (exactly at the deadline allowed, one minute after refused) and
  `confirming` while the email is Pending.
- Concurrency: cancel racing a door scan (exactly one wins, consistent state); 10 parallel cancels of one order → one
  refund.
- Crash/resume: refund gateway failure leaves Refunding → sweeper completes it; release failure → sweeper releases.
- Screening cancel refused one minute after `StartsAt`, allowed one minute before.
- Screening cancel with sales: every Paid order refunded with `screening_cancelled`, seats not released, used-ticket
  order refunded, sweeper finishes a missed order, emails queued.
- Cancellation email: content in both languages, Failed cancellation email does not trigger the undeliverable handler,
  outbox backfill to Confirmation.
- Sales revenue drops a cancelled order; door says cancelled.
- Web: button visibility by `cancellableUntil`, confirm dialog, refusal reasons translated, refund reason texts; admin
  cancel confirmation with the count.
- E2E: buy, cancel from the order page, see the refund and the cancelled tickets in My tickets.

## Left to the builder

Names of the generalized cancel operation and outbox kind enum, the exact wording of copy within the lines above, the
layout of the confirm dialog (following the existing admin/movie dialog patterns), where the sweeper step lives
(`OrderLifecycle` next to the undeliverable sweep).
