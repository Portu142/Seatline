# Seatline

[![CI](https://github.com/Portu142/seatline/actions/workflows/ci.yml/badge.svg)](https://github.com/Portu142/seatline/actions/workflows/ci.yml)
[![License: MIT](https://img.shields.io/badge/license-MIT-blue.svg)](LICENSE)

**Cinema ticketing for a cinema with several halls.** Pick your seat on a live seat map, pay, and walk in with a QR
ticket that can't be forged or used twice. ASP.NET Core (.NET 10) + PostgreSQL + React 19, tested end to end.

![The Seatline billboard in dark mode: "The seat you want, without the queue." above the week's screenings](docs/media/hero.png)

![Choosing two seats on the live seat map, paying on the simulated payment page and opening the ticket's QR code](docs/media/choosing-seats.gif)

## Run it in one command

Requirements: Docker with Compose v2.

```bash
git clone https://github.com/Portu142/seatline.git && cd seatline && docker compose up --build
```

Open http://localhost:4173. The API migrates the database and seeds a demo cinema on startup: six fictional films with
original poster art, three halls of different shapes (200, 104 and 46 seats), a rolling fortnight of screenings (last
week and next week) and seats already sold, so every screen looks like a cinema in use. Right after startup the API also
seeds 16 weeks of past screenings and sales in the background, so the admin Overview has history to chart within a
minute or so. Payments are **simulated** out of the box (no account, no keys, no real money); [Stripe test
mode](#paying-with-or-without-stripe) takes over when you add test keys. If `docker build` can't reach npm or NuGet on
your machine, see [Docker builds behind a broken container network](#docker-builds-behind-a-broken-container-network).

| What | URL |
|---|---|
| Web app | http://localhost:4173 |
| API docs (Swagger UI) | http://localhost:8080/swagger |
| Health | http://localhost:8080/health |
| Mailpit (the ticket emails) | http://localhost:8025 |

### Demo accounts

The sign-in page has a "Try it without an account" picker that fills these in for you.

| Who | Email | Role | Can |
|---|---|---|---|
| Lucía Ortega | `customer@seatline.dev` | customer | buy tickets, see them in **My tickets** |
| Daniel Ruiz | `admin@seatline.dev` | admin (box office) | manage films, halls and screenings, watch occupancy and sales, use the door |
| Sara Núñez | `validator@seatline.dev` | validator (door staff) | validate tickets at `/door` |

Password for all three: `Seatline2026!` (local default; set it with `DEMO_PASSWORD`). While they are seeded, the box
office cannot change these three accounts ([Users and roles](#users-and-roles)).

## Feature tour

**Pick a seat on a live map.** Every seat of the screening's hall, drawn as the hall is, with what is free, sold or
being chosen by someone else right now (SignalR pushes changes as they commit). Up to 8 seats are held for 10 minutes
while you pay.

![Seat map of a screening with three seats chosen and the €25.50 total beside the Continue button](docs/media/seat-map.png)

**Walk in with a QR that works once.** Each ticket's QR is signed with HMAC-SHA256; at the door, staff scan it with
the phone camera and get a full-screen verdict. The ticket is accepted by one conditional update, so the second scan
of the same code says "Already used".

<p>
  <img src="docs/media/door-valid.png" alt="Door verdict on a phone: a green screen saying VALID, Row G, Seat 9" width="390">
  <img src="docs/media/mobile-tickets.png" alt="My tickets on a phone: the scanned ticket shows Used, the other one Valid" width="390">
</p>

**Keep the door open when the connection drops.** The phone keeps the day's tickets, so staff go on scanning and get the
same verdicts, and the page says that the phone is deciding. When the connection returns it sends its admissions by
itself, and tells staff if a ticket was also let in by another phone. See
[Checking tickets without a connection](#checking-tickets-without-a-connection).

**Cancel a purchase, get your money back.** A customer can cancel a whole purchase, or just some of its seats, from
its order page until 2 hours before the screening and is refunded for the seats cancelled; the seats go back on sale
and a cancellation email confirms it. If the box office cancels a screening that has sales, every buyer is refunded
automatically.
See [Cancellations and refunds](#cancellations-and-refunds).

**Sell at the counter.** Box office staff open the **Sell** tab, pick a screening, hold seats on the same live map and
take the money themselves, in cash or by card, outside any payment gateway. The sale gets a purchase code (the last 8
characters of the order id, shown on the PDF and in Purchases), the tickets PDF can be printed at once, and an optional
email address gets the tickets by email. A counter sale is an ordinary order with no customer account, so the door,
sales and cancellations treat it like any other. See [Counter sales](#counter-sales).

**Draw your own halls.** The box office paints a hall's plan cell by cell (seats, accessible seats, aisles) with the
mouse, a finger or the keyboard, and the seat map customers see comes straight from it. Rows and seats are named for
you, an unsaved drawing survives a reload, and a hall that has had a screening keeps its plan. See
[Halls and the plan editor](#halls-and-the-plan-editor).

**Run the box office.** Films, screenings in any hall (overlaps are refused by the database), live occupancy per
screening and a sales view with tickets, revenue and occupancy for any day of the fortnight.

![Box office sales for one day: 483 tickets, €4,105.50 revenue, 60% average occupancy, one bar per screening](docs/media/sales.png)

**See how the cinema is doing.** The admin **Overview** tab opens on four headline figures (revenue, tickets sold,
average occupancy and counter share, each against the previous period of the same length) and four charts: revenue by
day split online and at the counter, occupancy per film, a day-by-time heatmap of which slots fill up, and the plan of
each hall with every seat darker the more often it sells. The period is the last 7 or 30 days or 8 weeks, ending
yesterday. The charts are hand-written SVG (no chart library), readable with a keyboard and a screen reader, each with a
"View data" table. **Export CSV** downloads one row per screening for the period, in English or Spanish to match the
site (the Spanish file uses ";" and decimal commas; cells that look like formulas are neutralised).

**Ticket types and discount codes.** Each held seat gets a ticket type (General, or Reduced (25 % off by default)
with proof asked at the door) and the order can carry one discount code. The server prices everything from the
current tariffs and coupon, so nothing the browser sends can lower the total, and checkout never lets a code go past
its limit, even when buyers race for the last use (a payment that completes late is honoured by design, the only
exception). Checkout and the quote are rate limited per user, so codes cannot be guessed at speed. Every ticket keeps
the type and the price actually paid; the box office edits tariffs and coupons in two admin tabs.

**In English or Spanish.** The site follows the device language, and so does everything it says: film titles and
synopses (the box office writes both), dates and prices, error messages, the confirmation email and the PDF tickets.

### Lighthouse

Production web container (`docker compose`, nginx), median of 3 runs with `node e2e/scripts/lighthouse.mjs --runs 3`.

| Page | Device | Performance | Accessibility | Best practices | SEO | CLS |
|---|---|---|---|---|---|---|
| Home | mobile | 100 | 100 | 100 | 100 | 0.000 |
| Login | mobile | 100 | 100 | 100 | 100 | 0.000 |
| Screening | mobile | 100 | 100 | 100 | 100 | 0.000 |
| Home | desktop | 100 | 100 | 100 | 100 | 0.000 |
| Login | desktop | 100 | 100 | 100 | 100 | 0.000 |
| Screening | desktop | 100 | 100 | 100 | 100 | 0.000 |

## The two hard problems

1. **Two people can never buy the same seat**, even if they click at the same millisecond.
   See [how it is prevented](#how-double-booking-is-prevented) below.
2. **Tickets can't be faked or reused.** Each QR carries an HMAC signature (live since block 4), and validation at the
   door marks the ticket as used in a single atomic update (block 5). See [Door validation and occupancy](#door-validation-and-occupancy).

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

Full reasoning, alternatives and test list: [ADR 0002](docs/adr/0002-preventing-double-booking.md).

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

Full reasoning and alternatives: [ADR 0003](docs/adr/0003-hold-and-payment-window.md).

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

Full reasoning and alternatives: [ADR 0004](docs/adr/0004-ticket-email-outbox.md).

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
  PDFs sent before block 9 used the first 8 hex digits instead; search those purchases by the customer's email.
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

## Door validation and occupancy

At the door, staff scan the QR with the phone camera (or type the code) and get a full-screen verdict: **Valid**,
**Already used** or **Not valid** (with the reason: forged, unknown, cancelled, or a ticket for another screening, which
names that screening and its hall).

- **Atomic, one-time acceptance.** Accepting is a single conditional update,
  `UPDATE "Tickets" SET "Status"='Used' ... WHERE "Id"=@id AND "Status"='Valid' AND "ScreeningId"=@screening`. Whoever
  gets one row back is the one that admitted the guest. When zero rows change, a follow-up read explains why, in this
  order: unknown ticket, cancelled, other screening, already used. No lock, no read-then-write gap: 20 parallel scans
  of one code produce exactly one `Valid`. Only one other path marks a ticket used: receiving the admissions a phone made
  [without a connection](#checking-tickets-without-a-connection), which locks the ticket's row.
- **Door opening time.** Tickets of a screening can be scanned from 45 minutes before it starts
  (`Screenings:DoorOpensMinutesBefore`); an earlier scan answers "too early" with the opening time and changes nothing.
- **One door, one hall.** The page opens on the screening it most likely wants and moves on to the next one of the same
  hall by itself, never to another hall; staff can choose any screening of the day.
- **Used tickets are never refunded**, except when the box office cancels the screening. An order with a `Used` ticket
  is never cancelled or refunded by a customer cancel, a box office single-order cancel or "no email, no charge": the
  cancel only touches `Valid` tickets inside the order lock and rolls back if any ticket is `Used`, and the sweep skips
  such orders.
- **Live occupancy, staff only.** `/admin` has an **Occupancy** tab: per screening, sold (valid + used), inside (used),
  held (live holds) and a seat map showing who is inside. It updates without reloading through the existing SignalR hub:
  staff call `WatchOccupancy` / `UnwatchOccupancy` (policy `Door`), join group `occupancy:{id}` and receive
  `OccupancyChanged` after every change to the counts (an accepted scan, a payment, a "no email, no charge" cancel,
  hold and seat changes, swept holds, a cancelled screening). The public seat map's group never hears door activity. The JWT travels as `access_token` in the
  query string only on `/hubs/seats`.
- **Camera.** QR reading uses [`barcode-detector`](https://github.com/Sec-ant/barcode-detector): the browser's native
  `BarcodeDetector` where it exists and zxing-wasm otherwise, served from our own assets (`html5-qrcode` was not used:
  last release in 2023). The camera starts only when staff tap the button and stops when they leave the page or the tab
  is hidden. Repeated reads of the same code within 3 seconds are ignored. Cameras need a **secure context**: `https`,
  or `localhost` on the same machine. A phone therefore needs an https deployment or, on Android, the USB cable, which makes
  the computer's site `localhost` on the phone too ([how](#android-over-the-usb-cable)). `http://<lan-ip>:4173` does not
  work for the camera; the manual code field works everywhere. With reduced motion the verdict is colour only.
- **Endpoints.** `POST /api/door/validate`, `GET /api/door/screenings`, `GET /api/door/tickets` and
  `POST /api/door/offline-scans` (validator or admin);
  `GET /api/admin/occupancy` and `GET /api/admin/screenings/{id}/occupancy-map` (admin). Every verdict is a 200;
  validate answers 404 for an unknown or cancelled screening and 400 for a malformed body, and is rate-limited per
  user (`RateLimiting:DoorRequestsPerMinute`, default 120 per minute).

Full reasoning and alternatives: [ADR 0005](docs/adr/0005-door-validation.md).

### Checking tickets without a connection

The door must have been opened once with a connection that day. It is prepared when it says **Ready to work offline**
with the time of its list; until then it says what is missing.

- **What the phone keeps.** The day's tickets, downloaded when the door opens and every minute while it is on screen:
  seat, type, status, who let each one in, and a SHA-256 of its code. No customer names, emails or prices, and no QR can
  be made from it. The fullest day of the demo cinema, 702 tickets, is 213 KB, sent compressed as under 40 KB each time.
- **When the phone decides.** When the server cannot be reached, fails (5xx) or takes more than 4 seconds. The phone then
  applies the server's rules in the server's order, by the server's clock even if its own is wrong, and tries the server
  again every 10 seconds. A ticket it does not have is "Not on this phone's list" and is not let in.
- **Reloading.** A small service worker, limited to `/door`, opens the door page again without a connection. The other
  pages need one and say so. The saved page also opens when the host answers with an error or a notice of its own. It
  opens only while the session of the person who signed in is valid: 7 days from the last
  time the phone had a connection and renewed it, or until they sign out.
- **Coming back.** The phone goes on deciding until its admissions are sent, in order, except that those of a ticket
  that is locked in the database are left for the end. Each is recorded with the time of the scan and the name of who
  made it. Every scan has its own id, so when an answer is lost and the scan is sent again
  it still counts once.
- **Admissions to check.** A ticket that another phone also let in, or that had been cancelled, is shown at the door
  until staff press "Got it", and stays in **Activity** (kind: Door).
- **Signing out.** The list is deleted. Admissions not sent yet stay on the phone, with a warning, and the next member of
  the door staff who signs in on it can send them; they keep the name of who made them.

**Limits**

- Phones without a connection do not know what the others let in: a copied QR can get in once through each. It is
  reported afterwards, not prevented. A phone catches a repeat of its own,
  except in the cases below.
- One rare case with a connection: the server admits a ticket but the answer is lost, and the phone cannot decide either
  (it has no list yet, or the ticket is newer than its list). The next time that code is shown on that phone it is let
  in, since it is normally the same guest trying again. A copy shown first would get in once.
- When the phone's storage cannot be read, not even at a second try, the server decides, and it does not know what the
  phone has not sent. A copy of a ticket let in without a connection before a reload, or in another tab, can then get
  in. It is reported later as let in twice. The page warns when it noted that admissions were waiting.
- If the connection is lost just as the phone renews its session and does not come back within 60 seconds, the next
  renewal is refused and closes every session of that account, on all its phones. Signing out on that phone after those
  60 seconds does the same. No admissions are lost: sign in again on each phone and they are sent. Give each person at
  the door an account of their own, so that one phone does not sign out the others.
- Tickets bought or cancelled after the time of the list are not known until the connection returns.
- If you work past midnight: until the last screening of the evening has ended, the phone only has the evening's tickets.
  A screening that starts after midnight needs a connection until then, even though the page says "Ready to work offline".
- A phone that is lost, broken or wiped before it sends its admissions loses them.
- Safari can delete what a site stored when it has not been used for about a week, admissions included. The page asks the
  browser to keep it, which is not a guarantee. Send them the same night.
- Tested in Chromium only. Safari, Firefox and real phones have not been tried: do the test below first.

To take this off the phones if it ever goes wrong, see
[Taking the offline door off the phones](docs/deployment.md#taking-the-offline-door-off-the-phones).

### Trying it on a phone, in flight mode

You need a computer and a phone. Getting ready takes a while the first time; the [steps](#the-test) take about 10
minutes for each phone. Nobody has done this test on a real phone yet, so trust what you see more than what is written
here.

#### Before you start

Do this once, on the computer:

1. **Start Seatline** with `docker compose up --build`, if it is not running, and open http://localhost:4173.
2. **Let the door open at any hour.** Normally it admits people from 45 minutes before the screening. In the project
   folder, put this line in the file `.env`:

   ```
   DOOR_OPENS_MINUTES_BEFORE=1440
   ```

   If there is no `.env`, create it with only that line. Do not copy `.env.example` for this: it has another database
   password, and a database that already exists would refuse it. Then run `docker compose up -d`, or nothing changes. When
   you have finished testing, delete the line and run it again.
3. **Know the accounts.** You will use two of the [demo accounts](#demo-accounts): the customer on the computer and the
   door staff on the phone. In a real cinema the box office creates the door account in **Users**, with **Add staff
   member**.
4. **Have a screening for today that has not started.** If it is late and there is none left, sign in as the box office,
   open **Box office**, then **Screenings**, and add one that starts later today with **Add screening**.
5. **Buy two seats for it.** Sign in as the customer, buy them (no real money is charged) and open **My tickets**. Each
   ticket has a **Show QR** button. Leave this page open.

#### Android, over the USB cable

With the cable, the address `localhost` on the phone reaches your computer, so nothing has to be published.

1. On the computer, install Google's
   [platform-tools](https://developer.android.com/tools/releases/platform-tools), which contain `adb`. On Windows, unzip
   them and open PowerShell in that folder; there, write `.\adb` where this guide says `adb`.
2. On the phone, turn on **Developer options**: in Settings, find **Build number** (usually in About phone) and tap it 7
   times. Then turn on **USB debugging** in Developer options.
3. Connect the cable. The phone asks whether to allow USB debugging from this computer: accept. Run `adb devices`: you
   should see one line that ends in `device`. If it ends in `unauthorized`, look at the phone and accept.
4. Run both commands. The first is for the site and the second for its API:

   ```bash
   adb reverse tcp:4173 tcp:4173
   adb reverse tcp:8080 tcp:8080
   ```

5. Open `http://localhost:4173` in Chrome on the phone. You should see the films.

**On Windows with Docker inside WSL**, run the `docker compose` commands in WSL and `adb` in PowerShell, on Windows, where
the phone is connected. Windows passes both ports on to WSL, so the commands are the same. To check it, open
http://localhost:4173 and http://localhost:8080/health in a browser on Windows: both must open.

In the test:

- **Cut the connection** means: turn on flight mode **and** unplug the cable. With the cable in, the phone still reaches
  the computer.
- **Bring it back** means: plug the cable in, turn off flight mode and run the two `adb reverse` commands again. They are
  forgotten when the cable is unplugged.

#### iPhone

**This cannot be done yet.** An iPhone needs Seatline published on the internet with `https`, and it is not published.
That is a job of its own: [docs/deployment.md](docs/deployment.md). A tunnel to your computer is not a shortcut: the site
is built with the API's address inside and the API only accepts the site's own address, so both would have to change.

Once it is published, open the address of the **web** (not the API's), for example `https://<your-site>.vercel.app`, in
Safari. Buy the tickets at that same address, and set `Screenings__DoorOpensMinutesBefore` to `1440` in the API's settings
instead of step 2 of "Before you start". **Cut the connection** means flight mode with Wi-Fi off too; **bring it back**
means turning flight mode off.

#### The test

1. **On the phone, sign in as the door staff and open Door** (in the menu). Choose your screening under "Screening".
   You see: "Ready to work offline. List of" and the time, within a few seconds. If it says "Not ready to work offline
   yet. Missing:", wait a little; if it does not change, stop here and note what is missing.
2. **Press "Start camera"** and allow the camera. You see: the camera's picture and "Point the camera at the QR code on
   the ticket."
3. **On the computer, press "Show QR" on the first ticket and scan it.** You see: a green screen, "Valid", with the row
   and the seat.
4. **Cut the connection. Then show the second ticket's QR and scan it.** You see: green, "Valid", after 4 seconds at most.
   Behind it, the page says "Offline: this phone decides." and "1 admission to send."
5. **Scan both tickets again.** You see: an amber screen, "Already used", with "Let in at", the time and the name of the
   door staff. The phone remembers both.
6. **Close the browser completely** (remove it from the recent apps), open it again and type the same address with `/door`
   at the end: on Android, `http://localhost:4173/door`. You see: the Door page, still with "Offline: this phone decides."
   and "1 admission to send."
7. **Choose your screening again, press "Start camera" and scan the second ticket.** You see: "Already used".
8. **Bring the connection back** and wait about 10 seconds. You see: "All sent." or "Ready to work offline.", and no
   admissions to send.
9. **On the computer, reload My tickets.** You see: both tickets say "Used".

If you see something else, write down the number of the step, what the phone said, its model and the version of its
browser.

## Payments, email and settings

### Paying: with or without Stripe

- **Out of the box (no keys):** a *simulated payment* page inside Seatline. It says clearly that no real payment
  happens and goes through the same confirmation path as Stripe.
- **With Stripe test mode:**
  1. Create a free Stripe account and, in test mode, copy the secret key (Developers → API keys, `sk_test_...`).
     The API refuses to start with any other kind of key.
  2. Put it in `.env` as `STRIPE_SECRET_KEY` (copy `.env.example` if you don't have one yet).
  3. Get the webhook signing secret once: `docker compose --profile stripe run --rm --no-deps stripe-cli listen --print-secret`,
     and put it in `.env` as `STRIPE_WEBHOOK_SECRET`.
  4. `docker compose --profile stripe up -d` (the `stripe-cli` service forwards webhooks to the API).
  5. Buy a ticket and pay with test card `4242 4242 4242 4242`, any future date and any CVC.

### Tickets and email locally

Buy a seat as the customer (simulated payment is fine), then open **My tickets** (`/tickets`) in the app and the
confirmation email in Mailpit at http://localhost:8025 (PDF attached). The same email is on the order page under
"See the email we sent you".

### Settings

Everything has a working default in `docker-compose.yml`; copy `.env.example` to `.env` to change it. The main ones:

| Setting (`.env` name) | Meaning |
|---|---|
| `Jwt__SigningKey` (`JWT_SIGNING_KEY`), `Tickets__SigningKey` (`TICKETS_SIGNING_KEY`) | Required, at least 32 characters each, never the same key. docker-compose has development defaults |
| `Seed__DemoUsers`, `Seed__DemoPassword` (`DEMO_PASSWORD`) | The three demo accounts and their password |
| `Seed__DemoCatalog` | Demo films, the three demo halls, the rolling fortnight of screenings and their seeded sales (on in docker-compose) |
| `Screenings__DoorOpensMinutesBefore` (`DOOR_OPENS_MINUTES_BEFORE`) | When the door starts admitting a screening (45 minutes before) |
| `Cancellations__Window` | How long before a screening customers can still cancel (`02:00:00`, 2 hours) |
| `Screenings__TimeZone` | The cinema's time zone (`Europe/Madrid`): cinema days, the billboard and the sales days follow it |
| `Stripe__SecretKey`, `Stripe__WebhookSecret` (`STRIPE_SECRET_KEY`, `STRIPE_WEBHOOK_SECRET`) | Empty: simulated payments. Test keys only |
| `Email__Enabled` (`EMAIL_ENABLED`) | `true` sends through SMTP (Mailpit in docker-compose); `false` (default elsewhere) stores the email as `NotSent` |
| `Email__From`, `Smtp__Host`, `Smtp__Port`, `Smtp__Username`, `Smtp__Password`, `Smtp__UseSsl` | Sender and SMTP server; docker-compose uses `mailpit:1025` without auth |
| `Cors__AllowedOrigins__0`, `Web__BaseUrl` | The web app's origin, and where payment pages send customers back |
| `VITE_API_URL` | Build-time API URL for the web app |
| `VITE_SITE_URL` | Build-time public address of the web, for link previews (Open Graph) and `sitemap.xml`. On Vercel it is the production domain when left out; anywhere else, leaving it out means no sitemap and a relative preview image, which most sites ignore |
| `VITE_DEMO_PASSWORD` | Build-time demo password that the sign-in buttons fill in (default `Seatline2026!`). Public: it ends up in the page |
| `Demo__Public` | `true` runs a [public demo](#public-demo-mode) that erases itself (`false` by default) |
| `Demo__ResetHours` | Hours between two resets of a public demo (1 to 168, default 24) |
| `Demo__ResetKey` (`DEMO_RESET_KEY`, rehearsal only) | Secret for a reset on demand, at least 32 characters; empty: there is none |

The full list, with production notes, is in [docs/deployment.md](docs/deployment.md#configuration-reference).

## Developing

### Without containers

```bash
docker compose up -d db                              # PostgreSQL on localhost:5433
(cd api && dotnet run --project src/Seatline.Api)    # API on http://localhost:8080, in one terminal
(cd web && npm install && npm run dev)               # web on http://localhost:5173, in another
```

Run the tests (they start their own PostgreSQL with Testcontainers, so Docker must be running):

```bash
cd api && dotnet test
```

Web checks: `cd web && npm run lint && npm run format:check && npm test && npm run build`.

The demo data assumes a fresh database. A development database that already holds real purchases from before the
sales seeder first ran keeps those screenings sparse (a screening with any order or reservation is never filled). To
demo from a clean state, start from a fresh volume: `docker compose down -v && docker compose up -d`.

After the history, a last demo step (once; it does nothing when the activity log already has an entry) seeds two
failed emails and the activity log. One past online order's confirmation is `Failed` after six attempts and the order is
refunded the way "no email, no charge" leaves it (with its `order.auto_cancelled` entry by the system); one
customer-cancelled order's cancellation notice is `Failed`, so Retry can be tried. The log gets an entry, attributed to
the seeded admin at the row's own time, for each counter sale of the last 14 days, plus a `created` entry for each seeded
tariff and coupon; nothing is invented and no edit is seeded.

### End-to-end tests

Playwright drives the real stack in a browser: a customer buys two seats and the door admits one ticket once, a customer
cancels one of two seats and keeps the other, the box office draws a hall, schedules a film in it and the door admits a
ticket for it, the back button asks before an unsaved drawing is left, door staff created in the panel lose access as
soon as their account is deactivated, the door goes on without a connection (after a reload, with two phones and with
two tabs) and the server records each ticket used once, and no page overflows at 375 px, with the widest plan in the
editor too. The `e2e` job in CI runs them on every pull request. Locally, start a throwaway stack (its own project name
and database volume, no demo catalogue) and point the specs at it:

```bash
docker compose -f docker-compose.yml -f docker-compose.e2e.yml up -d --build
(cd e2e && npm ci && npx playwright install chromium && npm test)
docker compose -p seatline-e2e down -v
```

The stack uses the same ports as the development one (stop it first with `docker compose stop`). Start from a fresh
stack for every run: the specs schedule their screenings in Hall 1, so a second run soon after the first collides
with it, and each run of `offline-door.spec.ts` adds 3 halls to a cinema that stops at 20. `E2E_BASE_URL` and
`E2E_API_URL` default to `http://localhost:4173` and `http://localhost:8080`; `PLAYWRIGHT_CHROMIUM_EXECUTABLE` points at
an already installed Chromium.

### Screenshots and GIF

The images in this README come from `e2e/scripts/media.mjs` (Playwright; the GIF is the Playwright video turned into a
palette-optimised GIF by the `ffmpeg` binary from `ffmpeg-static`). Run it against a fresh stack with a wide door
window, so the door shot can admit one of today's tickets:

```bash
docker compose stop                                   # the media stack uses the same ports; build failing? see the --network host section below
DOOR_OPENS_MINUTES_BEFORE=1440 docker compose -p seatline-media up -d --build
(cd e2e && npm ci && node scripts/media.mjs)          # writes docs/media/
docker compose -p seatline-media down -v && docker compose start
```

### Docker builds behind a broken container network

On some Docker-on-WSL2 setups the build container can't reach the package registries and `dotnet restore` or `npm ci`
fail inside `docker build` (seen on one WSL2 machine and intermittent; the Dockerfiles are fine, the same builds pass
in CI). Build the images on the host network and start the stack without rebuilding them:

```bash
docker build --network host -t seatline-api ./api
docker build --network host -t seatline-web --build-arg VITE_API_URL=http://localhost:8080 ./web
docker compose up -d --no-build
```

## Stack

| Layer | Technology |
|---|---|
| API | ASP.NET Core (.NET 10), EF Core, OpenAPI + Swagger UI |
| Database | PostgreSQL 17 |
| Auth | ASP.NET Core Identity, JWT access tokens + rotating refresh tokens, roles `customer` / `admin` / `validator` |
| Web | React 19 + TypeScript, Vite, React Router, TanStack Query, Tailwind CSS, React Hook Form + Zod |
| Tests | xUnit v3, `WebApplicationFactory`, Testcontainers (real PostgreSQL), Vitest |
| Delivery | Docker (chiseled .NET image with tzdata), Docker Compose, GitHub Actions, Dependabot |
| Live updates | SignalR (`@microsoft/signalr` client) |
| Payments | Stripe Checkout (test mode) + signed idempotent webhook, or a simulated gateway when no keys are set |
| Tickets | HMAC-signed QR codes (QRCoder), PDF (QuestPDF), email outbox + MailKit SMTP, Mailpit locally |
| Door | `barcode-detector` (native BarcodeDetector or zxing-wasm), atomic conditional update, staff-only SignalR group |
| End to end | Playwright (Chromium) against the Docker Compose stack, in CI; Lighthouse and README media scripts |

## How auth works

- `POST /api/auth/register` creates a **customer**, `POST /api/auth/login` returns a 15-minute access token (JWT) and
  a 7-day refresh token.
- Refresh tokens are stored **hashed** (SHA-256) and `POST /api/auth/refresh` rotates them: each one is used once, with
  one exception. For 60 seconds, and only while its replacement has not been used, the old token is accepted again.
  Without it, a phone that loses the answer to a renewal would look like a thief and be signed out in the middle of a
  shift. The cost is that a token stolen in that minute could also be renewed. Any other re-use of a rotated token is
  treated as theft and revokes every refresh token of the account (except for the shared accounts of a [public
  demo](#public-demo-mode)).
- The minute only covers a brief loss of connection. If the answer to a renewal is lost and the phone stays without a
  connection for longer, its next renewal is refused and closes every session of that account: this phone is signed out
  at once and the others within 15 minutes, when their access tokens expire. Signing out on that phone after the minute
  does the same. At the door nobody's admissions are lost: they stay on each phone and are sent after signing in again.
- Login, register and refresh are rate-limited per IP, and 5 wrong passwords lock the account for 5 minutes. Door
  validation is rate-limited per user (120 per minute by default), and holds, quotes and checkouts share a per-user
  limit (30 per minute by default), which also stops coupon codes being guessed through checkout's 409 reasons.
  The per-IP address is the last entry of `X-Forwarded-For`:
  [check it on the first deploy](docs/deployment.md#check-the-client-address), because if that is a proxy's address, all
  visitors share the limit.
- Role checks are policies: `/api/admin/*` needs `admin`; `/api/door/*` accepts `validator` or `admin`.
- The access token carries the account's **session version** (`sv`). On every authenticated request the API compares it
  with the account's, and checks that the account exists and is not deactivated (one primary-key read). A token that
  fails the check is not authenticated, so a closed session ends on its next request instead of when the token expires.
- Closing an account's sessions raises the version and deletes its refresh tokens. They are deleted, not revoked, so an
  old device presenting one is not treated as theft and does not end the person's next session.
- Signing in to a deactivated account with the right password answers 401 "Account deactivated"; with a wrong password
  it answers the usual 401.

## Headers, search engines and the cookie notice

- **Content policy.** The build writes it in the page (`web/build/pageHead.ts`), because only the build knows the API's
  address and the hash of the one inline script. The page can only load its own scripts and talk to its API.
- **Headers.** `web/security-headers.conf` (nginx) and `web/vercel.json` send the same ones: no framing, no type
  guessing, a short referrer, and the camera for this site only. A test keeps both files alike. The API sends its own.
- **Unknown addresses.** Both hosts answer 404 with the page that says so. They need the list of addresses of the app
  for that: a new route in `App.tsx` goes in both files too, and `web/build/hosts.test.ts` fails until it does.
- **Titles.** `web/src/lib/pageMeta.ts` gives each address its title and description in the visitor's language. Only
  the billboard, the screenings, sign-in and the cookie page are for search engines; the rest say `noindex`.
- **Link previews.** Sites that show previews do not run the page, so they get the English texts and image of
  `index.html`, with absolute addresses when the build knows [`VITE_SITE_URL`](#settings).
- **Cookie notice.** The site sets no cookies and has no analytics. It keeps in the browser what it needs to work and,
  only for who accepts, the light or dark theme. `/cookies` lists it all and lets the visitor change the answer. Anything
  new that is kept in the browser belongs in that list, and behind the answer if the site works without it.

## API endpoints

| Area | Endpoints |
|---|---|
| Auth | `POST /api/auth/register`, `login`, `refresh`, `logout`, `GET /api/auth/me` |
| Catalog (public) | `GET /api/movies`, `/api/movies/{id}`, `/api/screenings?from=&to=`, `/api/screenings/{id}`, `/api/auditoriums` |
| Seats | `GET /api/screenings/{id}/seats` (seat map, public), `POST /api/screenings/{id}/holds`, `GET /api/screenings/{id}/my-hold` and `DELETE /api/holds/{holdId}` (signed in) |
| Orders and payment | `POST /api/holds/{holdId}/checkout`, `GET /api/orders/{id}` (signed in); `POST /api/payments/stripe/webhook` (Stripe only, signed); `POST /api/orders/{id}/cancel` (owner, until 2 h before the screening: full refund); `POST /api/payments/simulated/{orderId}/pay` and `/cancel` (simulated gateway only) |
| Tickets and email | `GET /api/tickets`, `GET /api/tickets/{id}/qr.svg`, `GET /api/orders/{id}/tickets.pdf`, `GET /api/orders/{id}/email` (signed in, owner only, 404 otherwise) |
| Live seat map | SignalR hub `/hubs/seats` (`Watch` / `Unwatch`, event `SeatsChanged`); staff only: `WatchOccupancy` / `UnwatchOccupancy`, event `OccupancyChanged` |
| Door (validator or admin) | `POST /api/door/validate` (optional `scanId`: repeating it answers the same), `GET /api/door/screenings?date=`, `GET /api/door/tickets?date=` (the day's list for the phone), `POST /api/door/offline-scans` (up to 200 admissions made without a connection, one result each) |
| Counter sales (admin) | `POST /api/admin/counter-sales` (sell a held selection, cash or card), `POST /api/admin/counter-sales/quote`, `GET /api/admin/orders/{id}/tickets.pdf` |
| Public demo | `GET /api/demo` (public: whether this is a public demo and when it resets next), `POST /api/demo/reset` (header `X-Demo-Reset-Key`; 404 outside a public demo or without a key) |
| Users (admin) | `GET /api/admin/users?search=&role=&page=` (accounts, 50 per page with the total), `POST /api/admin/users` (create box office or door staff), `PUT /api/admin/users/{id}/role`, `POST /api/admin/users/{id}/deactivate`, `POST /api/admin/users/{id}/activate` |
| Halls (admin) | `GET/POST /api/admin/auditoriums` (every hall with its plan; create one), `GET/PUT/DELETE /api/admin/auditoriums/{id}`, `POST /api/admin/auditoriums/{id}/activate`, `POST /api/admin/auditoriums/{id}/deactivate`. A refusal is a 409 with a `reason`: `name_taken`, `has_screenings`, `has_upcoming_screenings`, `last_active` or `too_many` |
| Admin | `POST/PUT/DELETE /api/admin/movies`, `GET/POST /api/admin/screenings`, `PUT /api/admin/screenings/{id}`, `POST /api/admin/screenings/{id}/cancel` (with sales too, until it starts: buyers are refunded), `GET /api/admin/occupancy`, `GET /api/admin/screenings/{id}/occupancy-map`, `GET /api/admin/sales?date=`, `GET /api/admin/overview?from=&to=` (figures, previous period and per-day, per-film and per-slot aggregates for up to 366 days), `GET /api/admin/overview/seats?from=&to=&auditoriumId=` (the halls with screenings in the range, and how many of its screenings each seat of one hall was sold in; the first hall by default), `GET /api/admin/sales.csv?from=&to=` (the same range as a CSV, one row per screening), `GET /api/admin/orders?email=` or `?code=` (a customer's orders, or one purchase by its code), `POST /api/admin/orders/{id}/cancel` (box office cancel and refund of one order), `GET /api/admin/activity?from=&to=&actor=&category=&before=` (the activity log, 50 per page, newest first), `GET /api/admin/emails?before=`, `GET /api/admin/emails/count`, `GET /api/admin/emails/{id}` (the stored email) and `POST /api/admin/emails/{id}/retry` (failed and retrying emails, and the retry of a failed cancellation notice) |

Full contract in Swagger UI. Errors are RFC 7807 problem details.

## Admin pages

`/admin` has thirteen tabs: **Overview** (the landing tab: headline figures, four charts and the CSV export for the
last 7 or 30 days or 8 weeks), **Sell** (sell seats at the counter), **Movies** (list, create, edit, delete),
**Screenings** (list by day, create in the hall you choose with computed end time and inline overlap errors, cancel with
confirmation, refunding any buyers), **Halls** (draw, duplicate, deactivate), **Occupancy** (live sold / inside / held
per screening), **Sales** (tickets, revenue and occupancy per day and per screening, updated live), **Purchases** (find
a customer's orders by email, or any purchase by its code, and cancel it with a refund), **Activity** (who did what),
**Emails** (failed and retrying emails), **Tariffs**, **Coupons** and **Users** (staff accounts and roles). Door staff
use `/door`.

## Halls and the plan editor

A cinema has one or more halls, each with its own name, plan and seats. The **Halls** tab lists them with a miniature of
each plan, the number of seats and the upcoming screenings; a screening is scheduled in one of the active halls, and two
halls can show films at the same time.

- **Drawing.** Choose the size (up to 20 rows and 30 columns, aisles included) and a tool (seat, accessible seat or
  empty), then click or tap cells, or drag with the mouse or a pen. A letter or a number at the edge turns its whole row
  or column into an aisle, or fills it with seats. With a finger, dragging scrolls the plan. The keyboard works too:
  arrow keys move between cells, and Enter or Space paints.
- **Names.** Rows with seats are lettered from the screen (A to T) and seats numbered from the left, skipping the
  aisles. The empty rows and columns around the drawing are cut off when it is saved. A hall has 1 to 400 seats, its
  name is unique (capitals do not make another one, and invisible characters are refused) and at most 40 characters
  long, and a cinema has at most 20 halls.
- **Unsaved drawings.** A draft is kept in the browser tab, so a reload or an ended session does not lose it, and
  leaving the editor with changes asks first, with the browser's back button too.
- **What locks.** Tickets point at seats, so once a hall has had a screening its plan cannot change and it cannot be
  deleted (409 `has_screenings`): duplicate it to draw a new one from its plan. Its name cannot change while it has
  upcoming screenings (409 `has_upcoming_screenings`), because it is on tickets already sent.
- **Deactivating.** An inactive hall takes no new screenings; those already scheduled go on. The last active hall can be
  neither deactivated nor deleted (409 `last_active`).
- **Where the hall shows.** On the billboard and the seat map, on the payment and purchase pages, in My tickets, the PDF
  and the emails, at the door, in the Screenings, Sell, Occupancy, Sales and Purchases tabs of the box office, in the
  screening entries of its Activity tab, in the seat map of its Overview tab and in the last column of the sales CSV.
- **Activity.** Creating, editing, activating, deactivating and deleting a hall writes its entry, under the **Halls**
  kind of the Activity tab.
- **Demo halls.** Hall 1 (200 seats) comes with the database. `Seed__DemoCatalog` adds Hall 2 (104) and Hall 3 (46),
  with their screenings and sales, to a cinema with a single hall. An existing database gets them on its next start,
  and the seats and tickets of Hall 1 stay as they were.

## Activity log and emails

The **Activity** and **Emails** tabs of the box office answer "who changed this?" and "which customer never got their
email?".

- **What is recorded.** Creating, editing and deleting films; creating, editing and cancelling screenings; creating,
  editing, activating, deactivating and deleting halls; creating, editing, activating and deactivating tariffs and
  coupons; box office cancels of an order; counter sales; creating staff accounts, changing roles, deactivating and
  reactivating accounts; the order cancels the system makes when a confirmation email cannot be delivered; email
  retries; and, from the door without a connection, tickets let in twice or although cancelled, and admissions sent by
  somebody other than who made them. Each entry stores who (the staff member's name at that moment, or the system),
  what, the subject's label (a film title, a coupon code, an order code, a person's name but never their email) and, for
  edits, each field's before and after value. Long texts (synopsis, poster) are listed as changed, not shown.
- **What is not.** Reads, sign-ins, customer purchases and customer cancels (those are orders, visible in Purchases),
  and a save that changes nothing. Entries are append-only: no endpoint edits or deletes them.
- **Same transaction.** An entry is added to the same `DbContext` as the change it describes and committed with it, so a
  refused or failed action leaves no entry and a committed one can never lack its entry.
- **Reading it.** Newest first, 50 per page, filtered by day range (cinema days, up to 366), person and kind. The web
  turns each entry into a sentence in Spanish or English and shows the edited fields on request.
- **Emails tab.** Lists every email that is `Failed` and every one still `Pending` after at least one attempt, with the
  attempts, the last error, what happened to the purchase and the stored email when it was rendered. There are three
  kinds: confirmation, cancellation notice and **time change notice**. Its label counts the failed cancellation and
  time change notices. A failed time change notice reads "The customer has not been told the new time." (`notToldTime`).
  Retry exists only for a `Failed` **cancellation notice** or **time change notice**; a confirmation that fails has
  already been settled by "no email, no charge" (refunded, or kept when the screening had started or it was a counter
  sale), so retrying it is refused with 409 `not_a_cancellation`. Retry is also refused with 409 `email_disabled` while
  sending is off (`Email__Enabled=false`) and, when two admins press it together, succeeds once (the other gets
  `email_not_failed`). Each retry writes an `email.retried` entry.
- **Demo content.** The seeded demo has two failed emails and a log built from the seeded sales, tariffs and coupons
  (see [Developing](#developing)), so both tabs have something to show from the first start.

## Editing screenings

The **Screenings** tab has an **Edit** button on every screening that has not started. What can change depends on
whether anyone has bought a seat (a Paid order with at least one live ticket, online or at the counter) or holds one:

| Screening | Film | Time | Price |
|---|---|---|---|
| Not started, nothing sold or held | yes | yes (new start in the future) | yes |
| Not started, with buyers | no (cancel it and create a new one) | yes, under the 2 h rule | yes |
| Started or cancelled | no | no | no |

- **The 2 h rule.** With buyers, a screening moves only if neither its current start nor the new one is closer than
  the cancellation window (2 hours, `Cancellation:Window`; exactly 2 h before is allowed). Every buyer is then still
  inside their own cancellation window, so a customer who does not like the new time can still cancel online for a
  full refund. The form shows the refusal; the API answers 409 `too_close`.
- **Sales in progress.** A time change is refused (409 `sale_in_progress`) while a sale for that screening is being
  completed; try again in a moment.
- **Cinema time.** The Screenings list and the edit form show cinema time (Europe/Madrid), whatever the admin's device
  uses, and saving unchanged sends the same instant.
- **Time change notice.** Moving a screening with buyers writes one `Rescheduled` email per buyer who has an address,
  in the same transaction as the move: online buyers at their account address, counter buyers at the email left at the
  counter (none when they left none: the confirmation dialog counts them so the box office can tell them in person).
  The email shows the old and new time in cinema time, the hall, the live tickets with their QR codes and, for online
  buyers, the deadline for a full refund. The buyer keeps the normal right to cancel; nothing is cancelled or refunded
  automatically, and a failed notice never undoes the move.
- **Withdrawals.** A move withdraws the order's notices that are still pending, so a customer who has not yet been told
  about move A hears only about the final time, and the "before" in that email is the time they last knew. A
  whole-order cancel withdraws pending notices too; cancelling some of the seats does not. A pending confirmation is
  re-rendered with the new time.
- **Retry.** A notice that cannot be delivered shows up in the **Emails** tab as a "Time change notice" and can be
  retried there, like a cancellation notice.
- **Price.** A price change applies to new sales only; tickets already sold keep the price they were sold at.
- **Activity.** Each real change writes a `screening.updated` entry with the fields that changed and how many buyers
  were told. Saving without changing anything writes nothing and sends nothing, so a double click is harmless.
- **Try it against the demo.** In the Screenings tab pick a screening with sales more than 2 hours away, change its
  time, accept the confirmation ("Saved. N buyers will be told."), then open Mailpit at http://localhost:8025 for the
  emails and the **Emails** and **Activity** tabs of the box office for the rest.

## Users and roles

The **Users** tab of the box office decides who is a customer, who works at the box office and who works the door. It
lists every account (name, email, role, active or deactivated, creation date and last access), staff first, 50 per
page, with a search by name or email and a role filter. Last access is the last sign-in, registration or token refresh;
an account that has never signed in shows "Never". Dates are in cinema time.

- **Roles.** There are three fixed roles: customer, box office (`admin`) and door staff (`validator`). A role change
  leaves exactly one of them on the account.
- **Adding staff.** Name, email, role (box office or door) and an initial password of 8 to 128 characters with an
  upper-case letter, a lower-case letter and a digit. No email is sent, so hand the password over yourself. Customers
  register themselves.
- **Changing a role.** Any account can be changed, a customer included. The box office role gives full access to the
  panel. Anyone can register any email with a password of their own and emails are never verified, so before giving a
  customer account a staff role, check with the person that the account is theirs.
- **Deactivating and reactivating.** A deactivated account cannot sign in. Accounts are never deleted, because orders
  and the activity log point at them. A deactivated customer's tickets stay valid at the door and their orders are
  untouched.
- **No password change or reset.** The panel cannot change or reset a password, and neither can any other page.
- **Locks.** Nobody can change their own role or deactivate themselves (409 `own_account`). Every change runs in one
  transaction under a single lock that rereads who is asking, so two admins demoting each other at the same moment
  cannot both succeed and at least one active box office account always remains. While demo users are seeded
  (`Seed__DemoUsers`), the three demo accounts cannot be changed (409 `demo_account`). Creating staff with an email that
  is already registered answers 409 `email_taken`.
- **When a change takes effect.** On the person's next request. A role change, a deactivation or a reactivation closes
  their sessions (see [How auth works](#how-auth-works)), and the web signs them out on their next request that needs
  signing in. Saving the role an account already has, or repeating a deactivation or reactivation, changes nothing.
- **The live connection limit.** An already open SignalR connection is not cut: it keeps receiving seat updates (and,
  for staff, the notice that a screening's occupancy changed) until it reconnects. Those messages carry no personal
  data, and the counts behind the notice need a request, which is refused.
- **Activity.** Every account created, role change, deactivation and reactivation writes its line, under the **Users**
  kind of the Activity tab.

## Public demo mode

`Demo__Public=true` lets strangers share one Seatline, box office included, and recover by itself from whatever they
do. It is off by default, including in `docker compose up`.

- **What resets.** Every 24 hours (`Demo__ResetHours`) everything visitors can change is erased and seeded again:
  accounts and sessions, films, screenings, halls (back to the three demo halls with their own plans), purchases and
  tickets, coupons, ticket types (back to the two defaults), emails and the activity log. Only the roles stay. The API
  checks when it starts, before serving requests, and every minute while it runs. During a reset requests answer 503
  "Demo restarting" (2.5 seconds in a local rehearsal) and everybody is signed out; the past weeks of sales come back in
  the background.
- **What is hidden.** The box office sees other people's email addresses as `m•••@example.com`, and Users only finds
  one when it is typed whole. The demo accounts and the made-up addresses of the seeded sales are shown in full.
- **What is limited.** A film's poster must be one of the site's own (`/posters/<name>.svg`), wrong passwords never
  lock the demo accounts, and the API refuses to start with email sending on, a Stripe key or the demo data off.
- **What visitors do not share.** The demo accounts are everyone's, so a reused refresh token of one is refused without
  ending the other sessions, and the purchase and door limits count each client address apart (an IPv6 /64 network
  counts as one address).
- **What visitors see.** A strip on every page with the next reset, and a warning next to the fields that would take
  a real email or password.
- **Safety.** The mode only starts on a database with no users, films or orders and no hall other than an untouched
  Hall 1, or on one it marked itself, so turning it on over data you already have erases nothing: the API refuses to
  start.

Rehearse it on a throwaway stack (its own project name and database volume; it uses the same ports as the development
one):

```bash
docker compose stop
export DEMO_RESET_KEY="$(openssl rand -base64 48)"
docker compose -f docker-compose.yml -f docker-compose.demo.yml up -d --build --wait
```

Once http://localhost:4173 is up and lists the films, reset on demand from the same terminal:

```bash
curl -i -X POST http://localhost:8080/api/demo/reset -H "X-Demo-Reset-Key: $DEMO_RESET_KEY"
```

When you finish, throw the stack away and start the development one again:

```bash
docker compose -p seatline-demo down -v && docker compose start
```

Running it online: [docs/deployment.md](docs/deployment.md#public-demo).

## Deploy your own

There is no public demo: Seatline runs on your machine with the command above, and payments stay simulated unless you
add Stripe test keys. Everything needed to put it online is prepared but has not been deployed:

- **API** on [Render](https://render.com) from [`render.yaml`](render.yaml) (Docker, free plan, `/health` check;
  Render generates the JWT and ticket signing keys and the demo reset key). The blueprint deploys a
  [public demo](#public-demo-mode).
- **Database** on [Neon](https://neon.tech) (free PostgreSQL; the API accepts its `postgresql://` URL as is).
- **Web** on [Vercel](https://vercel.com) with root directory `web` and `VITE_API_URL` set to the API;
  [`web/vercel.json`](web/vercel.json) handles client-side routes and asset caching.

Step by step, every setting, the Stripe and email switches, and Railway / Fly.io alternatives:
[docs/deployment.md](docs/deployment.md).

## Repository layout

```
api/                 ASP.NET Core API (src/) and integration tests (tests/)
web/                 React + TypeScript single-page app
e2e/                 Playwright end-to-end tests (run against the Compose stack)
docs/adr/            Architecture decision records
docs/deployment.md   How to deploy (Render + Neon + Vercel, Railway, Fly.io)
docs/media/          README screenshots and GIF (generated by e2e/scripts/media.mjs)
docker-compose.yml   Local stack: API + PostgreSQL + web + Mailpit (+ Stripe CLI with `--profile stripe`)
docker-compose.e2e.yml  Override for the end-to-end run: own project and volume, no demo catalogue
docker-compose.demo.yml  Override to rehearse the public demo mode: own project and volume
```

## Decisions

- [ADR 0001: ASP.NET Core (.NET 10) and PostgreSQL](docs/adr/0001-dotnet-and-postgresql.md)
- [ADR 0002: One reservations table with a unique index to prevent double booking](docs/adr/0002-preventing-double-booking.md)
- [ADR 0003: A 10-minute hold, a 30-minute payment page, and what happens in between](docs/adr/0003-hold-and-payment-window.md)
- [ADR 0004: Ticket email through a transactional outbox, and no email means no charge](docs/adr/0004-ticket-email-outbox.md)
- [ADR 0005: Door validation: one conditional update, a staff-only live group, used tickets never refunded](docs/adr/0005-door-validation.md)

## Roadmap

- [x] **1. Foundation**: monorepo, Docker Compose, CI, accounts with roles
- [x] **2. Core** (done 28/11/2026, CI runs on first push): movies, hall, screenings, seat holds, concurrency tests, admin pages
- [x] **3. Purchase** (done 29/11/2026): billboard, live seat map (SignalR), holds with countdown, Stripe test payments (or simulated) with idempotent webhooks, late-payment sale-or-refund
- [x] **4. Tickets** (done 2/12/2026): signed QR codes, "My tickets", PDF, transactional email outbox with retries and an in-app viewer, no email no charge
- [x] **5. Door & box office** (done 4/12/2026): QR scanning with animated verdicts, atomic one-time acceptance, live occupancy tab for staff
- [x] **6. Polish** (done 7/12/2026): a demo cinema with original posters, a past week and seeded sales, box office sales tab, mobile layouts, clearer tickets and account pages, end-to-end tests in CI, Lighthouse ≥ 90 in every category on the measured pages, this README with screenshots and a GIF, deployment prepared
- [x] **7. Ticket types and coupons** (done 9/12/2026): General and Reduced tickets chosen per seat, discount codes with a use limit and expiry, prices computed and quoted by the server, tariffs and coupons tabs in the box office, tickets and sales showing the price actually paid
- [x] **8. Cancellations and refunds** (done 10/12/2026): customers cancel a whole purchase until 2 hours before the screening and get a full refund, the box office can cancel a screening with sales and refund every buyer, a cancellation email, used tickets never refunded by a customer, a sweeper backstop
- [x] **9. Counter sales** (done 12/12/2026): box office staff sell seats at the counter on the live map, paid in cash or by card outside any gateway, print the tickets PDF or email it, and find and cancel those sales by purchase code like any other order; sales and screening cancels show the counter share
- [x] **10. Admin panel** (done 22/12/2026)
  - [x] **10a. Overview** (done 18/12/2026): headline figures with previous-period deltas, three hand-written SVG charts and a CSV export of sales, over 16 weeks of seeded demo history
  - [x] **10b. Activity log and emails** (done 19/12/2026): an append-only log of what staff do, written in the same transaction as each change, an Activity tab with filters and an Emails tab that lists failed emails and retries failed cancellation notices, with demo content
  - [x] **10c. Editing screenings** (done 22/12/2026): admins edit the time and price of a screening, and the film while nothing is sold, with the 2 h rule and a time change email for every buyer
  - [x] **10d. Users and roles** (done 22/12/2026): the box office creates staff, changes roles and deactivates accounts, effective on the next request, with demo accounts locked and every change in the activity log
- [x] **11. Several halls and plan editor** (done 23/12/2026): as many halls as the cinema has, each with its own plan, drawn cell by cell in the box office; screenings, seat maps, tickets, the door and the sales figures know their hall, and the demo cinema has three
- [x] **12. Best-selling seats map** (done 23/12/2026): the overview draws the plan of each hall with every seat as dark as the share of the period's screenings it was sold in, with the rows that sell most and least, a detail per seat and a table
- [x] **13. Offline door** (done 26/12/2026): the door goes on checking tickets without a connection from the day's list on the phone, opens again after a reload, sends each admission once when the connection returns and reports the tickets let in twice

### Next (phase 2 and later)

Deliberately left out of the blocks above, so the demo does not offer them yet:

- Door staff assigned to one hall.
- Several API instances (SignalR backplane, distributed locks for the background workers).

## License

[MIT](LICENSE)
