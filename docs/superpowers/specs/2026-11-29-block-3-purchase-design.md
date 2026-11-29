# Block 3 — Purchase: billboard, live seat map and payment

Status: draft for approval · 2026-11-29

## Intent

Seatline is a portfolio project. A reviewer spends 2–5 minutes on it. Block 2 proved
that two people can never hold the same seat. Block 3 turns that into a purchase a
reviewer can make in under a minute: open the billboard, pick a time, choose seats
on a map that changes live when others choose, pay in Stripe test mode and land on a
confirmation. The parts that show engineering judgement are the payment webhook
(idempotent, signature-checked) and the honest handling of the gap between a 10-minute
seat hold and a payment page that Stripe keeps open for at least 30 minutes.

Block 3 ends when someone can buy from start to finish: with Stripe test keys in the
real Stripe Checkout, and without keys through Seatline's simulated payment page.

## Goals

- Public billboard: the next 7 days of screenings grouped by movie, on the home page.
- Screening page with an interactive seat map of Hall 1: choose 1–8 seats, see the
  total, hold them, pay.
- Live updates: every open map of a screening shows seats changing state (held,
  released, expired, sold) without reloading.
- Payment through a swappable gateway: **Stripe Checkout (test mode)** when keys are
  configured, otherwise a **simulated payment** page inside Seatline. Both end in the
  same confirmation code path.
- Stripe webhook: signature verified, idempotent (a repeated event never sells twice
  or refunds twice).
- Late payments handled: when the hold has expired, sell anyway if the seats are still
  free, otherwise refund automatically.
- When a hold expires, its open Stripe payment page is closed.
- Order confirmation page that waits for the webhook and then shows the result.
- The three block-2 follow-ups fixed (see "Block 2 follow-ups").
- Tests: integration tests for checkout, webhook, late payment and live updates;
  Vitest for the web's selection and countdown logic.
- README and ADR updated (payment flow diagram, ADR 0003 on the hold/payment gap).

## Non-goals (later blocks)

- QR tickets, "My tickets", email, PDF (block 4). The confirmation page is the end of
  the journey in this block.
- Door validation and occupancy dashboard (block 5).
- Customer-initiated cancellations and refunds (phase 2). The only refunds in this
  block are automatic ones for late payments that cannot be honoured.
- Several API instances (SignalR backplane, distributed locks for the sweeper).
- Payment methods other than cards; asynchronous payment methods.
- Deployment: only when Portu asks.

## Anti-goals

- Any way to mark seats as sold without a confirmed payment. The simulated payment
  endpoints must not exist when Stripe is configured.
- Trusting the browser for prices or for "payment succeeded": the amount is computed
  on the server and only the webhook (or the simulated gateway on the server) confirms.
- Charging someone for seats they don't get without refunding them.
- Real movie titles or posters.

## Approaches considered (payment when there are no Stripe keys)

| | Approach | Trade-off |
|---|---|---|
| A | Stripe only; tests mock the Stripe SDK. | Simplest. Anyone cloning the repo (a reviewer) cannot buy without a Stripe account, and CI cannot test a purchase end to end. |
| **B (chosen)** | A payment gateway interface with two implementations: Stripe when keys are set, a simulated gateway otherwise, with its own page in the web. Both feed the same event handler. | Works straight after cloning, CI covers the whole flow, and the separation of the payment provider is visible in the code. Slightly more code. |
| C | stripe-mock container. | No hosted payment page and no webhooks, which is what we want to show. |

Portu picked **B** on 2026-11-29.

Decided without alternatives worth listing: Stripe Checkout (hosted page, decided in
the project plan on 2026-11-27), SignalR for live updates (project plan), the Stripe CLI
container for local webhooks.

## Customer journey (agreed with Portu)

1. **Billboard (`/`)**: headline, then day tabs for the next 7 days and, for the chosen
   day, each movie with its duration, age rating and start times. The decorative seat
   preview is removed. Choosing a time opens the screening.
2. **Screening (`/screenings/:id`)**: movie, date and time, price; the seat map; a summary
   (chosen seats and total) beside the map on desktop and fixed below it on mobile.
   - Anyone can see the map and select seats. Continuing requires signing in; after
     sign-in the user returns to the screening with the same selection.
   - Continuing holds the seats and shows a 10:00 countdown with "Pay €17.00".
   - Seats that others hold or buy change state live. If one of *my selected but not
     yet held* seats is taken, it is dropped from my selection with a short notice.
   - On mobile the map scrolls horizontally with seats large enough to tap (≥ 28 px).
3. **Payment**: Stripe Checkout, or the simulated payment page.
   - Cancel → back to the screening with the hold and countdown intact; paying again
     reuses the same order.
   - Pay → the confirmation page.
4. **Confirmation (`/orders/:id`)**: "Confirming your payment…" until the order is
   settled, then "Purchase confirmed" with movie, date, time, seats and total. If the
   payment arrived too late and the seats were gone: "Your payment was refunded" with
   the reason.
5. When the countdown reaches zero the map says the hold ran out and lets the user
   choose again.

All new text exists in English and Spanish (`web/src/i18n`).

## Design

### Orders

New `Orders` table and `OrderSeats` table.

`Order`: `Id`, `UserId`, `ScreeningId`, `HoldId`, `Amount` (numeric(8,2), EUR),
`Status`, `Provider` (`stripe` | `simulated`), `ProviderSessionId` (unique, nullable
until created), `ProviderPaymentId` (nullable), `RefundReason` (nullable), `CreatedAt`,
`PaidAt`, `ClosedAt`.

`OrderSeat`: `OrderId`, `SeatId`, `Row`, `Number` — a snapshot of the seats bought,
which block 4 will turn into tickets.

`Status`:

- `Pending` — payment page open.
- `Paid` — seats sold to this order.
- `Expired` — payment page closed without paying (hold ran out, hold replaced or
  released, or Stripe expired the session).
- `Refunding` — paid, seats could not be sold, refund decided but not yet confirmed by
  the gateway (see "Refunds").
- `Refunded` — money returned.

Transitions happen only in the payment event handler (below), inside a transaction
that locks the order row (`SELECT … FOR UPDATE`). A transition from a final state is a
no-op that still answers success, which is what makes repeated events harmless.

`Order.HoldId` is a plain column, not a foreign key: holds have no table of their own,
only the `HoldId` on reservation rows, which stays on the rows after they are sold.
*(Builder's call, confirmed.)*

Status and payment are per order. Each order is paid at most once and is either sold
or refunded on its own.

### Checkout

`POST /api/holds/{holdId}/checkout` (signed in, owner of the hold):

- 404 if the hold does not exist, is not the caller's or has expired.
- If the hold already has a `Pending` order, return it (`{ orderId, paymentUrl }`):
  pressing Pay twice or coming back from a cancelled payment never creates a second
  order or a second Stripe session.
- Otherwise compute the amount on the server (seats × screening price), create the
  order and its seats, ask the gateway for a payment page and return its URL.
- Stripe session: mode `payment`, one line item "Movie title — date time, N seats",
  `client_reference_id` = order id, metadata `orderId`, `expires_at` = order creation + 31 min
  (Stripe's minimum is 30), `success_url` = `{Web:BaseUrl}/orders/{orderId}`,
  `cancel_url` = `{Web:BaseUrl}/screenings/{screeningId}`. Created with an idempotency
  key derived from the order id.

`GET /api/orders/{id}` (signed in, owner): status, amount, screening (movie title,
start, end), seats, refund reason. Polled by the confirmation page.

`GET /api/screenings/{id}/my-hold` (signed in): the caller's live hold on that
screening, if any (`holdId`, seats, `expiresAt`, pending `orderId`). Lets the screening
page restore the countdown after a reload or a cancelled payment. If the hold's last
order is `Expired` but the hold is still live, there is no pending order and the page
simply shows Pay again, which creates a new order.

### Payment gateway

```
IPaymentGateway
  CreatePaymentPageAsync(order, description) -> (sessionId, url)
  ExpireAsync(sessionId)                      // best effort; "already completed" is not an error
  RefundAsync(paymentId)
```

- `StripePaymentGateway` (Stripe.net), registered when `Stripe:SecretKey` is set.
- `SimulatedPaymentGateway`, registered otherwise. Its URL is the web page
  `/pay/simulated/{orderId}`, which shows the order and two buttons. They call
  `POST /api/payments/simulated/{orderId}/pay` and `/cancel` (signed in, owner).
  These endpoints are only mapped when the simulated gateway is active. `pay` raises
  the same Paid event the Stripe webhook raises. `cancel` behaves like Stripe's cancel
  link: it only sends the user back to the screening and leaves the order `Pending`, so
  paying again reuses it. *(My call: keeps both gateways identical.)* Refund and expire
  are no-ops that record what happened.
- Startup logs which gateway is active. The simulated page says clearly that no real
  payment happens.

### Payment events

One handler, used by both the webhook and the simulated endpoints:

- **Paid(orderId, paymentId)**
  1. Lock the order. If it is `Paid`, `Refunding` or `Refunded`: done (repeat; a
     `Refunding` order resumes its refund, see "Refunds").
  2. If the order's hold is still live → `ConfirmHoldAsync` → `Paid`.
  3. If `ConfirmHoldAsync` says `AlreadySold` and those Sold rows belong to *another*
     paid order (a second payment page for the same hold completed in a race) → refund
     this order with reason "duplicate payment". *(My call.)*
  4. Otherwise (hold expired, swept, replaced or the screening changed) → sell the
     order's seats directly: all or nothing, only if the screening is still scheduled
     and has not started. Seats that are free, or held by **the same user** in a live
     hold, can be taken: the payer's own new hold on those seats is converted, not
     blocked by the unique index. *(My call: the payer should never be refunded for
     seats they are holding themselves.)* Success → `Paid`.
  5. Otherwise → refund with a reason ("seats taken", "screening cancelled",
     "screening already started", "duplicate payment").
  This applies even when the order is `Expired`: a payment that completes just as the
  session is being closed is still honoured or refunded, never lost.
- **Expired(orderId)** — `Pending` → `Expired`. Does not touch the hold: the user may
  still be on the screening page with time left and press Pay again, which creates a
  new order.

**Refunds** *(my call)*: the decision and the network call are split so a crash or a
retry never refunds twice or leaves the order stuck.

1. In the locked transaction: set `Refunding` with the reason, commit. No network call
   while the order row is locked.
2. Call `RefundAsync` with the Stripe idempotency key `refund-{orderId}`.
3. Set `Refunded`. If step 2 or 3 fails, the next delivery of the event (Stripe
   retries) or the sweeper picks up `Refunding` orders and repeats steps 2–3; the
   idempotency key makes the repeat safe.

**Locking** *(my call)*: every path that changes reservation rows (hold, release,
confirm, direct late sale, sweep, screening cancel) uses the block-2 lock order:
user/screening lock, then seat locks ascending, then the screening row, then the rows.

`ConfirmHoldAsync` returns a result instead of a bool: `Sold`, `AlreadySold` (this hold
was already sold — the repeat case), `Gone` (expired or swept), `Closed` (screening
cancelled or started).

### Stripe webhook

`POST /api/payments/stripe/webhook` (anonymous, only when Stripe is configured):

- Verifies the `Stripe-Signature` header with `Stripe:WebhookSecret`; 400 when invalid.
- `checkout.session.completed` with `payment_status = paid` → Paid.
- `checkout.session.expired` → Expired.
- Other event types → 200 and ignored.
- Answers 200 once handled (including repeats) and 5xx on unexpected errors so Stripe
  retries.

### Closing payment pages when a hold ends

- The sweeper, besides deleting expired holds, finds `Pending` orders whose hold has
  expired, calls `ExpireAsync` and marks them `Expired`.
- Releasing a hold or replacing it with a new one does the same for that hold's pending
  order (after the hold change commits; best effort).
- Cancelling a screening (admin) also expires its pending orders and broadcasts the
  freed seats. A payment that completes anyway is refunded ("screening cancelled").
  *(My call.)*
- If Stripe reports the session already completed, nothing is marked: the `Paid` event
  is on its way and is handled as above.

### Live seat map

- SignalR hub at `/hubs/seats`, anonymous. Clients call `Watch(screeningId)` /
  `Unwatch(screeningId)` and join the group `screening:{id}`.
- After any change commits, the server sends `SeatsChanged { screeningId, seats: [{ id,
  state }] }` with only the seats that changed: hold, release, replace, sweep of expired
  holds, sale, direct late sale, screening cancellation.
- The message has no owner information. Each client knows its own hold from the API.
- On (re)connect the client re-fetches the full map, so a missed message only costs one
  refresh.
- The sweeper must report which seats of which screenings it removed (delete … returning,
  or select then delete in one transaction).

### Web

- New routes: `/screenings/:id`, `/orders/:id`, `/pay/simulated/:orderId`. The home page
  becomes the billboard.
- Seat map component built from the current decorative preview (same SVG shapes and
  colours), with seats as buttons: keyboard reachable, `aria-pressed`, labels such as
  "Row E, seat 10, available".
- Selection survives the sign-in round trip (sessionStorage, keyed by screening).
- Countdown driven by the server's `expiresAt`.
- `@microsoft/signalr` client; reconnects automatically.
- Vitest for pure logic: selection rules (max 8, taken seats dropped), countdown
  formatting, language detection.
- Movie details for the billboard come from the existing public movies endpoint,
  combined in the client with the screenings list.

### Block 2 follow-ups

1. `ConfirmHoldAsync` distinguishes "already sold" from "expired" (see above).
2. Release and confirm take the same advisory locks as holds (fixes the rare 500 when a
   user changes a hold while it is being confirmed).
3. A 409 on a taken seat no longer writes an EF error line to the log.

### Configuration

| Key | Purpose |
|---|---|
| `Stripe:SecretKey` | Test secret key (`sk_test_…`). When empty, the simulated gateway is used. |
| `Stripe:WebhookSecret` | Signing secret of the webhook endpoint (`whsec_…`). Required when the secret key is set. |
| `Web:BaseUrl` | Where Stripe sends the customer back (`http://localhost:4173` locally). |

A key that does not start with `sk_test_` makes the API refuse to start: Seatline never
takes real money.

Locally, a `stripe-cli` service in docker-compose (Compose profile `stripe`, off by
default) forwards webhooks to the API. The README explains getting the keys from a free
Stripe account and the webhook secret from `stripe listen --print-secret`.

### Tests

API integration tests (real PostgreSQL, simulated gateway unless stated):

- Checkout: amount computed on the server; second call returns the same order; not my
  hold → 404; expired hold → 404.
- Paid with a live hold → seats sold, order `Paid`. The same event again → no change.
- Paid after the hold expired, seats free → sold. Seats taken → `Refunded`, refund
  called once even when the event repeats.
- Paid after the screening was cancelled or started → `Refunded`.
- Sweeper expires pending orders of expired holds and calls `ExpireAsync`.
- Replacing a hold expires its pending order.
- Webhook: bad signature → 400; `completed` and `expired` events map to the handler
  (Stripe events built and signed in the test with a test secret, no network).
- Simulated endpoints are not mapped when Stripe is configured.
- Concurrency: many late payments for the same seats → exactly one sold, the rest
  refunded.
- Two orders for the same hold both paid → one `Paid`, the other `Refunded`
  ("duplicate payment").
- Late payment while the payer holds the same seats again → sold to the payer, no refund.
- Refund that fails once → order stays `Refunding`, a retry completes it, the gateway
  sees the same idempotency key.
- Screening cancelled with a pending order → order `Expired`, `ExpireAsync` called,
  seats broadcast.
- SignalR: a client watching a screening receives `SeatsChanged` after a hold, a release
  and a sale.

Web: Vitest as above; lint, format and build as today. CI runs both.

## Left to the builder

- Package versions, file layout, component names.
- Exact wording of new copy (following the existing voice; both languages).
- Polling interval of the confirmation page and when it gives up and shows "still
  confirming, refresh later".
- How the summary and countdown look, within the visual identity.
- Whether `OrderSeats` uses a composite key or its own id.
