# Purchases

How a seat goes from chosen to paid, and what happens when something fails on the way.

![Seat map of a screening with three seats chosen and the €25.50 total beside the Continue button](media/seat-map.png)

## How double booking is prevented

One table, `SeatReservations`, stores every held and sold seat, with a **unique index on `(ScreeningId, SeatId)`**.
That index is the guarantee: whoever inserts second loses, no matter how the requests interleave. The API never
"checks, then inserts".

```mermaid
sequenceDiagram
    autonumber
    actor Ana
    actor Ben
    participant API as Seatline API
    participant DB as PostgreSQL

    Ana->>API: POST /api/screenings/{id}/holds {E10}
    Ben->>API: POST /api/screenings/{id}/holds {E10}
    API->>DB: Ana: BEGIN, advisory locks (fixed order), INSERT (screening, E10)
    API->>DB: Ben: BEGIN, advisory locks (fixed order)
    Note over DB: Ben waits for Ana's lock
    DB-->>API: Ana: COMMIT, E10 held
    API-->>Ana: 201 Created, expires in 10 min
    DB-->>API: Ben: INSERT (screening, E10) violates the unique index (23505)
    API->>DB: Ben: ROLLBACK
    API-->>Ben: 409 Conflict, takenSeatIds: [E10]
```

- Holds are **all-or-nothing** (1 to 8 seats) in a single transaction and last **10 minutes**. Expired holds are
  ignored by every read and cleared on demand; a sweeper also deletes them every 60 s (housekeeping, not correctness).
- Advisory locks taken in a **fixed order** only make contenders queue instead of deadlocking.
- Cancelling a screening locks its row first; holds re-check the status under a share lock, so no hold survives a
  cancellation, and a hold on a cancelled screening can never be confirmed as sold.
- Two screenings can never overlap in the same hall: a PostgreSQL **exclusion constraint** (`btree_gist`) enforces it.
- Proven by tests on real PostgreSQL: **50 users racing for one seat produce exactly one winner**, and **300 buyers
  for 200 seats never sell more than 200 seats or the same seat twice**.

Full reasoning, alternatives and test list: [ADR 0002](adr/0002-preventing-double-booking.md).

## How a purchase works

Holds last 10 minutes, but Stripe keeps a payment page open for at least 30 (Seatline asks for order creation + 31
minutes, since Stripe's minimum is 30). So Seatline treats "payment arrived" and
"hold still alive" as two separate facts, and never charges for seats it can't give.

```mermaid
sequenceDiagram
    autonumber
    actor Ana
    participant Web as Seatline web
    participant API as Seatline API
    participant Pay as Stripe Checkout / simulated page
    participant DB as PostgreSQL

    Ana->>API: POST /api/holds/{holdId}/checkout {ticket types, coupon code}
    API->>DB: lock the hold owner, then the coupon; price the seats from current tariffs
    API->>DB: Order Pending (amount = sum of seat prices - coupon discount, computed on the server)
    API->>Pay: create payment page (idempotency key checkout-{orderId})
    API-->>Ana: paymentUrl
    Ana->>Pay: pays
    Pay->>API: signed webhook checkout.session.completed
    API->>DB: lock the order row, one handler for every event
    alt hold still live
        API->>DB: seats Sold, order Paid
    else hold expired but seats free
        API->>DB: sell the order's seats directly, order Paid
    else seats taken / screening cancelled or started / duplicate
        API->>DB: order Refunding (commit), then refund, then Refunded
    end
    API-->>Web: seat changes over SignalR (after commit)
    Web->>API: GET /api/orders/{id} (polls until settled)
```

- **Priced on the server, quoted first.** The page shows the total from `POST /api/holds/{holdId}/quote`, but checkout
  prices again from the current tariffs and coupon and charges that figure, so a stale quote in another tab changes
  nothing. A coupon that was deactivated or expired since the quote answers 409 and creates no order.
- **Checkout never takes a coupon past its limit.** It takes a PostgreSQL advisory lock per coupon (after the
  hold-owner lock, never while an order row is locked) and counts the orders using it (`Pending`, `Paid`, `Refunding`) before
  inserting its own, so two buyers racing for the last use get one winner. An order that expires or is refunded
  releases its use; a late payment is honoured even past the limit (and logged).
- **Idempotent webhook:** the signature is verified, the order row is locked, an event for a `Paid` or `Refunded`
  order is a no-op and one for a `Refunding` order resumes the refund with the same idempotency key, so Stripe
  retrying never sells or refunds twice.
- **Late payments are sold or refunded, never lost:** if the hold ran out but the seats are still free (or the payer
  holds them again), the order is honoured; otherwise it is refunded automatically with a reason.
- **Two-phase refunds:** `Refunding` is committed first, the gateway call happens with no lock held, then
  `Refunded`. A crash is resumed by the next delivery or the sweeper, with the same Stripe idempotency key.
- **Closing payment pages:** when a hold expires, is replaced or released, or its screening is cancelled, the open
  payment page is expired.
- **Live seat map:** a SignalR hub (`/hubs/seats`) pushes only the seats that changed, after the transaction commits.
- **Never real money:** the API refuses to start with a Stripe key that isn't `sk_test_...`, and the simulated
  payment endpoints don't exist when Stripe is configured.

Full reasoning and alternatives: [ADR 0003](adr/0003-hold-and-payment-window.md).

## Tickets and email

Paying produces one ticket per seat, and an email with those tickets, without ever losing the email or keeping money
for tickets nobody received.

- **Signed codes.** A ticket's QR holds `SL1.{ticketId}.{signature}`: the signature is an HMAC-SHA256 of the ticket id
  with a server-only key (`Tickets__SigningKey`), checked in constant time. The code carries nothing to edit; seat,
  screening and status are looked up in the database.
- **Created with the payment.** Tickets and the confirmation email are inserted in the same transaction that marks the
  order `Paid`. The unique index on `(ScreeningId, SeatId)` ignores `Cancelled` tickets, so freed seats can be resold.
- **My tickets.** `/tickets` lists upcoming and past screenings with each QR (full screen for the door) and a PDF with
  one page per ticket. The order page also shows the tickets, the PDF and **"See the email we sent you"**, which opens
  the stored email, so the demo can show it even though its accounts use fake addresses.
- **Transactional outbox.** The email is stored with the `Paid` transaction and a background worker sends it. Failed
  sends are retried after 30 s, 2 min, 5 min, 10 min and 15 min. "Sent" means the SMTP server accepted it.
- **No email, no charge.** If the 6th attempt fails, the tickets are cancelled and the order goes to `Refunding`
  (committed first), the seats are released afterwards in a separate step under the per-hold lock (skipped if another
  order of that hold is `Paid`), and the usual two-phase refund (`refund-{orderId}`) returns the money. A sweep repairs
  a missed call or seats still sold, so a crash cannot leave a half-cancelled order.
- **Sending is optional.** With `Email__Enabled=false` (the default outside docker-compose) rows are `NotSent`, the
  viewer explains that the demo does not send email, and nobody is refunded. docker-compose enables sending to
  [Mailpit](http://localhost:8025).

Full reasoning and alternatives: [ADR 0004](adr/0004-ticket-email-outbox.md).

### Cancellations and refunds

- **Customer cancel.** The order page shows **Cancel purchase** (with a confirmation dialog) once the confirmation
  email is out, until `StartsAt - Window`. `Cancellations__Window` defaults to 2 hours; the deadline is inclusive, and
  the order's `cancellableUntil` field tells the web when it ends. The dialog lists the order's `Valid` seats as
  checkboxes, all ticked: the customer unticks the ones to keep and is refunded the price paid for the rest (no
  fee). Cancelling every seat closes the order; cancelling some leaves it `Paid` with the others still valid.
- **Choosing seats.** `POST /api/orders/{id}/cancel` takes an optional body `{ "ticketIds": [...] }`. Without a body
  (or with no ids, or an empty list) every `Valid` seat is cancelled, as before; an id that is not a ticket of the
  order is a 400. A chosen seat already cancelled is refused with `already_cancelled`.
- **Refund records.** Every refund is a row of its own (amount, reason, `Pending` then `Refunded`, whether it closes
  the order) and its cancelled tickets point to it. Each record has one idempotency key (`refund-{refundId}`), so a
  retry never refunds twice. The cancel that leaves no seat standing refunds the remainder (the order's amount minus
  what earlier records refunded), so rounding never leaves cents behind. A record the gateway has not completed stays
  `Pending` and the sweeper resumes it. The order page lists the refunds under the tickets (**Refunds**: date, seats,
  amount, status) and each one has its own cancellation email.
- **Same safe path as "no email, no charge".** Under the order and hold-payment locks the chosen tickets become
  `Cancelled`, the refund record is added (the order goes to `Refunding` only when it is the last seat) and the
  cancellation email is queued, all in one commit. Afterwards the seats go back on sale and the usual two-phase refund
  runs with no lock held. A double tap or two tabs produce one cancel, one refund and one email; the rest are refused
  with a 409.
- **Refusals.** `POST /api/orders/{id}/cancel` answers 409 with a `reason`: `not_paid` (already cancelled or never
  sold), `confirming` (the confirmation email is still being sent), `too_late` (inside the window),
  `already_cancelled` (a chosen seat was cancelled meanwhile), `ticket_used` and `screening_cancelled`. Someone
  else's order is a 404. The web translates the code.
- **Used tickets are never refunded by a customer.** If a chosen seat was already scanned at the door, the cancel
  rolls back and answers `ticket_used`; seats already used that were not chosen do not matter. A cancel racing a
  door scan has exactly one winner.
- **The box office cancels a single order, or some of its seats.** The **Purchases** tab of `/admin` finds a customer
  by their full email (trimmed, case-insensitive) and lists their Paid, Refunding and Refunded orders, newest first
  (at most 50). Each order that can still be cancelled shows a checkbox per `Valid` seat (all ticked) and a **Cancel**
  button; the others say why. `POST /api/admin/orders/{id}/cancel` takes the same optional `{ "ticketIds": [...] }`
  body as the customer endpoint: the box office cancels the seats it chooses, or every remaining `Valid` seat without
  a body. The order can be cancelled until its screening starts (no 2-hour window), never when a chosen seat was
  already used at the door, and not while its confirmation email is still going out. The refund covers the seats
  cancelled, and the cancel that leaves no seat standing refunds the remainder. The seats go back on sale, the coupon
  use is freed once the order is closed and refunded, and a cancellation email goes out for each refund. Like a
  customer cancel, it is left out of sales (only Paid orders count); its refund reason is `box_office_cancelled`.
  Refusals are 409 with a `reason` (`not_paid`, `screening_started`, `screening_cancelled`, `confirming`,
  `already_cancelled`, `ticket_used`); a ticket that is not in the order is a 400 and an unknown order a 404.
- **The box office cancels a screening with sales,** any time before it starts (after that: 409 `screening_started`).
  The screening stops selling at once, every Paid order is cancelled with reason `screening_cancelled` and refunded in
  the background, so the request returns promptly. Here the money returns even if a ticket was already used (the
  screening will not take place), and the seats are not put back on sale.
- **Cancellation email.** Every path queues an email (outbox `Kind=Cancellation`, in the order's language) saying the
  purchase was cancelled and the amount refunded. A confirmation that was never sent is withdrawn so it cannot go out
  after the cancel, and a failing cancellation email never triggers "no email, no charge".
- **Sweeper backstop.** The background sweeper finishes anything a crash left half done: orders stuck in `Refunding`,
  seats still sold after a customer cancel or a box office cancel, and Paid orders of a cancelled screening that were never cancelled (that
  step runs before the undeliverable-email step).
- **My tickets** links each row to its order (**View purchase**), where a cancelled order shows as refunded.
- **Demo data.** The seeder includes three customer-cancelled orders in upcoming screenings (Refunded, tickets
  `Cancelled`, seats free, a `NotSent` confirmation and cancellation email each), they appear in My tickets (Cancelled)
  and on their order page (Refunded, "You cancelled..."), and are left out of sales revenue and counts. One more
  upcoming order is partly cancelled: still `Paid`, its last seat `Cancelled` with its own refund record and a
  `NotSent` cancellation email, the other seats valid.

### Counter sales

- **Selling.** `POST /api/admin/counter-sales` turns the staff member's own hold into a Paid order with
  `Provider = counter`, no customer (`UserId` null), the seller in `SoldById`, a `PaymentMethod` (`cash` or `card`) and
  an optional `CustomerEmail`. The price is computed by the server like any checkout (ticket types and one discount
  code; the code's one-use-per-customer rule is skipped, since there is no customer). `POST /api/admin/counter-sales/quote`
  prices the hold without selling. Selling is allowed while the screening is Scheduled and has not started; a seat
  held online meanwhile gives the usual 409 `seats not available` and nothing is sold. Only `admin` can sell:
  validators and customers get a 403.
- **No gateway, no refund by gateway.** Nothing is charged through the system, so a sale that fails at the last step
  leaves an `Expired` order with no tickets and no refund record, and cancelling a counter order completes at once
  with no gateway call; the box office is told how much to give back, in cash or by card.
- **Tickets.** `GET /api/admin/orders/{id}/tickets.pdf` returns the PDF of any order for staff, to print at the counter.
  With an email the confirmation goes through the same outbox as online orders, but it never blocks the sale: if it
  fails, the order stays Paid and the seats stay sold ("no email, no charge" applies to online orders only).
- **Purchase code.** The last 8 hex digits of the order id, in upper case (the first 8 of a time-ordered id are shared
  by orders created minutes apart). The online order number on the PDF and in the email uses the same code, so
  customers and staff see one code everywhere. It is only 32 random bits, so over time two purchases can share a
  code: the code search lists every matching purchase rather than promising exactly one. Order numbers in emails and
  PDFs sent before 12/12/2026 used the first 8 hex digits instead; search those purchases by the customer's email.
- **One admin account per till.** A hold belongs to one user and one screening, so two tills sharing a login would
  replace each other's hold. Give every till its own admin account.
- **Finding a sale.** **Purchases** searches by customer email or, for counter sales (which have no account), by
  purchase code: `GET /api/admin/orders?email=` or `?code=`. Each row says whether it was sold online or at the counter
  (cash or card); a code search lists all the purchases that match it. A customer whose email was given at the counter never sees the order in My tickets.
- **Sales.** Sales figures count counter sales like any Paid order and show the counter share
  (`counterTicketsSold`, `counterRevenue`); a screening cancel reports `counterRefunds`.
- **Demo data.** The seeder adds four counter sales by `admin@seatline.dev` in one upcoming screening: cash with an
  email, cash without, card with an email, card without. They are Paid with Valid tickets and count in sales; they get
  no email row.
